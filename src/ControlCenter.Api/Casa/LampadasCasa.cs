using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControlCenter.Api.Infra;
using ControlCenter.Api.Ponte;
using ControlCenter.Aparelhos;
using ControlCenter.Contracts;
using Microsoft.Extensions.Options;

namespace ControlCenter.Api.Casa;

/// <summary>
/// As lâmpadas Tuya direto pela rede, sem o PC. Os comandos valem para todas as do arquivo, em paralelo, e dão certo se ao
/// menos uma obedecer. Segue as regras do app: ajustar nunca acende uma lâmpada apagada, e ligar ou desligar zera o timer.
/// </summary>
public sealed class LampadasCasa(IOptions<OpcoesCasa> opcoes, IConfiguration config, IHostEnvironment ambiente, ILogger<LampadasCasa> log)
{
    // curtos: a Alexa desiste do comando em 8 s, e uma lâmpada sem energia não pode gastar esse tempo todo
    private const int TimeoutMs = 1500, Tentativas = 1;

    // classe, e não record: o IP muda com o tempo, e ela é chave de dicionário
    private sealed class Lampada(string id, string nome, string chave)
    {
        public string Id => id;
        public string Nome => nome;
        public string Chave => chave;
        public volatile string Ip = "";
        public double Versao = 3.3;
    }

    private sealed record Leitura(bool Ligada, string Modo, int Brilho, int Temperatura, int Matiz, int Saturacao, int Timer);

    private readonly SemaphoreSlim _vez = new(1, 1);
    private IReadOnlyList<Lampada>? _lampadas;

    // ---------------- comandos ----------------
    public Task<EstadoLampada> EstadoAsync(CancellationToken ct) => NaVez(() => Resumir(LerTodas(Carregar())), ct);

    public Task<EstadoLampada> EnergiaAsync(bool ligar, CancellationToken ct) => NaVez(() =>
    {
        // zera o timer junto: um timer ativo inverteria o estado quando terminasse
        var obedeceram = Comandar(Carregar(), _ => new JsonObject { ["20"] = ligar, ["26"] = 0 });
        // só relê quem obedeceu, para não esperar de novo pelas que estão sem energia. A lâmpada demora um instante para
        // refletir o comando, então o que acabou de ser pedido vale mais do que a leitura
        return Resumir(LerTodas(obedeceram)) with { Online = true, Ligada = ligar, TimerSegundos = 0 };
    }, ct);

    public Task<EstadoLampada> AjustarAsync(AjusteLampada a, CancellationToken ct) => NaVez(() =>
    {
        var acesas = Acesas();
        var novas = acesas.ToDictionary(x => x.Key, x => x.Value with
        {
            Modo = a.Matiz != null || a.Saturacao != null || (a.Temperatura == null && x.Value.Modo == "colour") ? "colour" : "white",
            Brilho = a.Brilho ?? x.Value.Brilho,
            Temperatura = a.Temperatura ?? x.Value.Temperatura,
            Matiz = a.Matiz ?? x.Value.Matiz,
            Saturacao = a.Saturacao ?? x.Value.Saturacao,
        });
        var obedeceram = Comandar(novas.Keys, l =>
        {
            var n = novas[l];
            return n.Modo == "colour" ? Cor(n.Matiz, n.Saturacao, n.Brilho) : Branco(n.Brilho, n.Temperatura);
        });
        return Resumir(obedeceram.ToDictionary(l => l, l => novas[l]));
    }, ct);

    public Task<EstadoLampada> TimerAsync(int minutos, CancellationToken ct) => NaVez(() =>
    {
        var acesas = Acesas();
        var obedeceram = Comandar(acesas.Keys, _ => new JsonObject { ["26"] = minutos * 60 });
        return Resumir(obedeceram.ToDictionary(l => l, l => acesas[l] with { Timer = minutos * 60 }));
    }, ct);

    /// <summary>Um comando por vez: cada lâmpada aceita poucas conexões ao mesmo tempo.</summary>
    private async Task<T> NaVez<T>(Func<T> acao, CancellationToken ct)
    {
        await _vez.WaitAsync(ct);
        // quem pediu pode desistir de esperar, mas a vez só é devolvida quando o comando termina de verdade
        var tarefa = Task.Run(() =>
        {
            try { return acao(); }
            finally { _vez.Release(); }
        }, CancellationToken.None);
        return await tarefa.WaitAsync(ct);
    }

    // ---------------- lâmpadas ----------------
    private IReadOnlyList<Lampada> Carregar()
    {
        if (_lampadas != null) return _lampadas;
        string pasta = Setup.PastaDados(config, ambiente.ContentRootPath);
        string arquivo = opcoes.Value.ArquivoLampadas is { Length: > 0 } a ? Path.GetFullPath(a, pasta) : Path.Combine(pasta, "lamp_config.json");
        List<Lampada> lista;
        try
        {
            var itens = JsonNode.Parse(File.ReadAllText(arquivo))?["lampadas"] as JsonArray ?? [];
            lista = itens.OfType<JsonObject>().Select(Ler).Where(l => l.Id.Length > 0 && l.Chave.Length == 16).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            log.LogError("Não consegui ler {Arquivo}: {Erro}", arquivo, e.Message);
            throw new PonteException(ErrosPonte.Indisponivel, "As lâmpadas não estão configuradas no servidor.");
        }
        if (lista.Count == 0) throw new PonteException(ErrosPonte.Indisponivel, "As lâmpadas não estão configuradas no servidor.");

        // os avisos corrigem um IP que mudou. Num container sem a rede do host eles não chegam, e vale o IP do arquivo
        Tuya.Registrar = m => log.LogInformation("{Aviso}", m);
        Tuya.Ouvir((id, ip, versao) =>
        {
            if (lista.FirstOrDefault(l => l.Id == id) is not { } l) return;
            if (l.Ip != ip) log.LogInformation("{Nome}: encontrada em {Ip}", l.Nome, ip);
            l.Ip = ip;
            if (versao > 0) l.Versao = versao;
        });
        return _lampadas = lista;
    }

    private static Lampada Ler(JsonObject o) => new(
        o["id"]?.ToString() ?? "",
        o["nome"]?.ToString() is { Length: > 0 } n ? n : "Lâmpada",
        o["local_key"]?.ToString() ?? "")
    {
        Ip = o["ip"]?.ToString() ?? "",
        Versao = double.TryParse(o["version"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 3.3,
    };

    private JsonObject? Chamar(Lampada l, uint comando, JsonObject extra)
    {
        if (l.Ip.Length == 0)
        {
            log.LogWarning("{Nome}: sem IP conhecido", l.Nome);
            return null;
        }
        var r = Tuya.Call(l.Ip, l.Id, l.Chave, l.Versao, comando, extra, TimeoutMs, Tentativas);
        if (r.Ok) return r.Data ?? new JsonObject();
        log.LogWarning("{Nome}: falha em {Ip}: {Codigo} {Mensagem}", l.Nome, l.Ip, r.Err, r.Message);
        return null;
    }

    /// <summary>Devolve as que obedeceram. Nenhuma: falha.</summary>
    private IReadOnlyCollection<Lampada> Comandar(IEnumerable<Lampada> alvos, Func<Lampada, JsonObject> dps)
    {
        var ok = new ConcurrentBag<Lampada>();
        Parallel.ForEach(alvos, l =>
        {
            if (Chamar(l, Tuya.CmdControl, new JsonObject { ["dps"] = dps(l) }) != null) ok.Add(l);
        });
        return ok.IsEmpty ? throw new PonteException(ErrosPonte.Indisponivel, "A lâmpada não respondeu.") : ok;
    }

    private ConcurrentDictionary<Lampada, Leitura> LerTodas(IEnumerable<Lampada> alvos)
    {
        var lidas = new ConcurrentDictionary<Lampada, Leitura>();
        Parallel.ForEach(alvos, l =>
        {
            if (Chamar(l, Tuya.CmdDpQuery, [])?["dps"] is JsonObject dps) lidas[l] = Interpretar(dps);
        });
        return lidas;
    }

    private Dictionary<Lampada, Leitura> Acesas()
    {
        var lidas = LerTodas(Carregar());
        if (lidas.IsEmpty) throw new PonteException(ErrosPonte.Indisponivel, "A lâmpada não respondeu.");
        var acesas = lidas.Where(x => x.Value.Ligada).ToDictionary();
        return acesas.Count > 0 ? acesas
            : throw new PonteException(ErrosPonte.Conflito, "A lâmpada está desligada. Ligue-a antes de ajustar.");
    }

    /// <summary>A referência é uma lâmpada acesa: é o brilho dela que faz sentido mostrar para o grupo.</summary>
    private static EstadoLampada Resumir(IReadOnlyDictionary<Lampada, Leitura> lidas)
    {
        var r = lidas.Values.FirstOrDefault(x => x.Ligada) ?? lidas.Values.FirstOrDefault();
        return r == null
            ? new EstadoLampada(true, false, false, 50, 50, "white", 30, 1000, 0, false)
            : new EstadoLampada(true, true, r.Ligada, r.Brilho, r.Temperatura, r.Modo, r.Matiz, r.Saturacao, r.Ligada ? r.Timer : 0, false);
    }

    // ---------------- DPs: 20 liga, 21 modo, 22 brilho, 23 temperatura, 24 cor HSV em hex, 26 timer ----------------
    private static JsonObject Branco(int brilho, int temperatura) =>
        new() { ["21"] = "white", ["22"] = Math.Max(10, brilho * 10), ["23"] = temperatura * 10 };

    private static JsonObject Cor(int matiz, int saturacao, int brilho) =>
        new() { ["21"] = "colour", ["24"] = $"{matiz:x4}{saturacao:x4}{Math.Max(10, brilho * 10):x4}" };

    private static Leitura Interpretar(JsonObject dps)
    {
        string modo = dps["21"]?.ToString() == "colour" ? "colour" : "white";
        int matiz = 30, saturacao = 1000, valor = 1000;
        string hsv = dps["24"]?.ToString() ?? "";
        if (hsv.Length == 12 && long.TryParse(hsv, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _))
        {
            matiz = Convert.ToInt32(hsv[..4], 16) % 360;
            saturacao = Math.Clamp(Convert.ToInt32(hsv[4..8], 16), 0, 1000);
            valor = Convert.ToInt32(hsv[8..], 16);
        }
        int brilho = modo == "colour" ? valor : Inteiro(dps["22"], 500);
        return new Leitura(
            dps["20"] is JsonValue v && v.TryGetValue(out bool ligada) && ligada, modo,
            Math.Clamp((int)Math.Round(brilho / 10.0), 1, 100),
            Math.Clamp((int)Math.Round(Inteiro(dps["23"], 500) / 10.0), 0, 100),
            matiz, saturacao, Inteiro(dps["26"], 0));
    }

    private static int Inteiro(JsonNode? n, int padrao) => n is JsonValue v && v.TryGetValue(out int i) ? i : padrao;
}
