using System.Globalization;
using System.Text;
using System.Text.Json;
using ControlCenter.Api.Ponte;
using ControlCenter.Contracts;

namespace ControlCenter.Api.Alexa;

/// <summary>O que a Alexa deve falar, e se a conversa acaba aí.</summary>
public sealed record Fala(string Texto, bool Encerrar = true, bool Sucesso = true);

/// <summary>Traduz cada intent num comando. As frases que levam até eles estão em tools/alexa/modelo-pt-BR.json.</summary>
public sealed class HabilidadeAlexa(IPonte ponte, ILogger<HabilidadeAlexa> log)
{
    /// <summary>A Alexa espera 8 s. Passar disso vira um erro genérico dela, então a resposta sai antes.</summary>
    internal TimeSpan Limite { get; init; } = TimeSpan.FromSeconds(6.5);

    private const string Ajuda = "Você pode dizer: ligar a TV, apagar a luz, modo TV, abrir Xbox, cena filme ou trocar o áudio.";

    public async Task<Fala> ResponderAsync(JsonElement intent, CancellationToken ct)
    {
        string nome = Texto(intent, "name");
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limite.CancelAfter(Limite);
        try
        {
            return await ExecutarAsync(nome, intent, limite.Token);
        }
        catch (PonteException e)
        {
            log.LogWarning("Alexa: {Intent} falhou ({Codigo}): {Mensagem}", nome, e.Codigo, e.Message);
            return new Fala(e.Codigo == ErrosPonte.Interno ? "Deu um erro ao executar o comando." : e.Message, Sucesso: false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // o comando pode ter sido executado: dizer que falhou, ou que o PC está desligado, seria chute
            log.LogWarning("Alexa: {Intent} passou de {Limite}", nome, Limite);
            return new Fala("O comando está demorando. Ainda não tive a confirmação.", Sucesso: false);
        }
    }

    public static Fala Abertura() => new("Control Center pronto. " + Ajuda, Encerrar: false);

    private Task<Fala> ExecutarAsync(string nome, JsonElement intent, CancellationToken ct) => nome switch
    {
        "TvLigarIntent" => Tv("ligar", "Ligando a TV.", ct),
        "TvDesligarIntent" => Tv("desligar", "Desligando a TV.", ct),
        "TvHdmiIntent" => Entrada(Slot(intent, "entrada"), ct),
        "TvVolumeIntent" => Volume(Slot(intent, "acao"), ct),
        "LampadaIntent" => Lampada(Slot(intent, "acao"), ct),
        "ModoTvIntent" => ModoTv(ct),
        "ModoConsoleIntent" => Console(Slot(intent, "launcher"), ct),
        "AplicarCenaIntent" => Cena(Slot(intent, "cena"), ct),
        "TrocarAudioIntent" => Audio(Slot(intent, "saida"), ct),
        "AMAZON.HelpIntent" => Pronta(Ajuda, encerrar: false),
        "AMAZON.StopIntent" or "AMAZON.CancelIntent" or "AMAZON.NavigateHomeIntent" => Pronta("Até mais."),
        _ => Pronta("Não entendi. " + Ajuda, encerrar: false),
    };

    // ---------------- casa ----------------
    private async Task<Fala> Tv(string acao, string fala, CancellationToken ct)
    {
        await ponte.PedirAsync<bool>(ComandosPonte.TvCasa, new ComandoTvCasa(acao), ct);
        return new Fala(fala);
    }

    private Task<Fala> Entrada(string entrada, CancellationToken ct) => entrada switch
    {
        _ when Tem(entrada, "pc", "computador", "notebook", "2", "dois") => Tv("pc", "TV no PC.", ct),
        _ when Tem(entrada, "fire", "stick", "1", "um") => Tv("outro", "TV no Fire Stick.", ct),
        _ => Pronta("Qual entrada: PC ou Fire Stick?", encerrar: false),
    };

    private Task<Fala> Volume(string acao, CancellationToken ct) => acao switch
    {
        _ when Tem(acao, "mudo", "mute", "silenci") => Tv("mudo", "Pronto.", ct),
        _ when Tem(acao, "baix", "abaix", "diminu", "menos") => Tv("volume_menos", "Baixei o volume da TV.", ct),
        _ when Tem(acao, "aument", "sub", "mais") => Tv("volume_mais", "Aumentei o volume da TV.", ct),
        _ => Pronta("Aumentar, baixar ou deixar no mudo?", encerrar: false),
    };

    private async Task<Fala> Lampada(string acao, CancellationToken ct)
    {
        // desligar primeiro: "desligar" também contém "ligar"
        bool? ligar = Tem(acao, "deslig", "apag") ? false : Tem(acao, "lig", "acend") ? true : null;
        if (ligar is not { } l) return new Fala("Acender ou apagar a luz?", Encerrar: false);
        await ponte.PedirAsync<EstadoLampada>(ComandosPonte.LampadaEnergia, new AjusteEnergia(l), ct);
        return new Fala(l ? "Luz acesa." : "Luz apagada.");
    }

    // ---------------- PC ----------------
    private async Task<Fala> ModoTv(CancellationToken ct)
    {
        await ponte.PedirAsync<EstadoTv>(ComandosPonte.Tv, new AjusteTv(true, true), ct);
        return new Fala("Modo só TV ativado.");
    }

    private async Task<Fala> Console(string qual, CancellationToken ct)
    {
        var (launcher, fala) = qual switch
        {
            _ when Tem(qual, "xbox") => ("xbox", "Abrindo o Xbox na TV."),
            _ when Tem(qual, "steam") => ("steam", "Abrindo a Steam na TV."),
            _ when Tem(qual, "sair", "fech") => ("sair", "Saindo do modo console."),
            _ when Tem(qual, "altern", "troc") => ("alternar", "Alternando entre Xbox e Steam."),
            _ => ("", ""),
        };
        if (launcher.Length == 0) return new Fala("Xbox ou Steam?", Encerrar: false);
        await ponte.PedirAsync<EstadoTv>(ComandosPonte.Console, new AjusteConsole(launcher, true), ct);
        return new Fala(fala);
    }

    private async Task<Fala> Cena(string falada, CancellationToken ct)
    {
        if (falada.Length == 0) return new Fala("Qual cena?", Encerrar: false);
        // a voz chega em minúsculas e às vezes sem acento; o nome certo é o da lista
        var cenas = await ponte.PedirAsync<List<Cena>>(ComandosPonte.Cenas, null, ct);
        var nome = cenas.Select(c => c.Nome).FirstOrDefault(n => Normalizar(n) == falada);
        if (nome == null) return new Fala($"Não achei a cena {falada}.", Sucesso: false);
        await ponte.PedirAsync<ResultadoCena>(ComandosPonte.AplicarCena, new ArgsCena(nome), ct);
        return new Fala($"Cena {nome} aplicada.");
    }

    private async Task<Fala> Audio(string falada, CancellationToken ct)
    {
        var pedido = new AjusteAudio(null, true);
        if (falada.Length > 0)
        {
            var saidas = (await ponte.PedirAsync<EstadoGeral>(ComandosPonte.Estado, null, ct)).Audio?.Saidas ?? [];
            var nome = saidas.FirstOrDefault(s => Normalizar(s) == falada)
                ?? saidas.FirstOrDefault(s => Normalizar(s).Contains(falada, StringComparison.Ordinal));
            if (nome == null) return new Fala($"Não achei a saída de áudio {falada}.", Sucesso: false);
            pedido = new AjusteAudio(nome, null);
        }
        var r = await ponte.PedirAsync<EstadoAudio>(ComandosPonte.Audio, pedido, ct);
        return new Fala(r.SaidaAtual is { } atual ? $"Áudio em {atual}." : "Áudio trocado.");
    }

    // ---------------- texto ----------------
    private static Task<Fala> Pronta(string texto, bool encerrar = true) => Task.FromResult(new Fala(texto, encerrar));

    /// <summary>Alguma palavra começa assim. Por palavra, para "um" não ser achado dentro de outra.</summary>
    private static bool Tem(string texto, params string[] inicios) =>
        texto.Split(' ').Any(p => inicios.Any(i => p.StartsWith(i, StringComparison.Ordinal)));

    private static string Texto(JsonElement e, string campo) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(campo, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    /// <summary>O nome cadastrado na skill, quando a Alexa reconheceu um sinônimo ("fone" → "JBL"); senão, o que foi falado.</summary>
    private static string Slot(JsonElement intent, string nome) =>
        Campo(intent, "slots") is { } slots && Campo(slots, nome) is { } s ? Normalizar(Reconhecido(s) ?? Texto(s, "value")) : "";

    private static string? Reconhecido(JsonElement slot)
    {
        if (Campo(slot, "resolutions") is not { } r || !r.TryGetProperty("resolutionsPerAuthority", out var fontes)
            || fontes.ValueKind != JsonValueKind.Array) return null;
        foreach (var fonte in fontes.EnumerateArray())
            if (Campo(fonte, "status") is { } status && Texto(status, "code") == "ER_SUCCESS_MATCH"
                && fonte.TryGetProperty("values", out var valores) && valores.ValueKind == JsonValueKind.Array && valores.GetArrayLength() > 0
                && Campo(valores[0], "value") is { } valor && Texto(valor, "name") is { Length: > 0 } achado)
                return achado;
        return null;
    }

    private static JsonElement? Campo(JsonElement e, string nome) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    /// <summary>Minúsculas, sem acento e sem espaço sobrando.</summary>
    internal static string Normalizar(string s) => string.Concat(
        s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
}
