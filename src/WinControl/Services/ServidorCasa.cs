using System.Net;
using System.Net.NetworkInformation;
using System.Net.WebSockets;
using System.Text.Json;
using ControlCenter.Contracts;

namespace WinControl.Services;

/// <summary>
/// Mantém uma conexão aberta com a API no servidor, por onde chegam os comandos da Alexa e da rede. É o PC que conecta:
/// não há porta aberta aqui. Os comandos são os mesmos do <see cref="ApiBridge"/>.
/// </summary>
public static class ServidorCasa
{
    public sealed class Dados
    {
        public bool Ativo { get; set; }
        public string Endereco { get; set; } = "";
        public string Chave { get; set; } = "";
    }

    public enum Situacao { Desligado, Conectando, Conectado, ChaveRecusada, SemServidor }

    private const int MaxSimultaneos = 4;
    private static readonly TimeSpan ConexaoEstavel = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private static readonly object Trava = new();
    private static readonly SemaphoreSlim Acordar = new(0, 1);
    private static CancellationTokenSource? _parar;

    private static string Arquivo => Path.Combine(AppPaths.Dir, "servidor.json");

    public static Dados Cfg { get; private set; } = new();
    public static Situacao Agora { get; private set; } = Situacao.Desligado;

    public static void Start()
    {
        try { if (File.Exists(Arquivo)) Cfg = JsonSerializer.Deserialize<Dados>(File.ReadAllText(Arquivo), Json) ?? new(); }
        catch (Exception e) { Log.Write($"servidor.json inválido: {e.Message}"); }
        // a rede voltou (Wi-Fi, saída da suspensão): tenta já, em vez de cumprir a espera
        NetworkChange.NetworkAddressChanged += (_, _) => Cutucar();
        Reiniciar();
    }

    /// <summary>Salva e reconecta. Devolve a mensagem de erro, ou null.</summary>
    public static string? Definir(bool ativo, string endereco, string chave)
    {
        endereco = endereco.Trim();
        chave = chave.Trim();
        if (ativo)
        {
            if (EnderecoServidor.Ler(endereco, ProtocoloPc.Caminho).erro is { } erro) return erro;
            if (chave.Length < ProtocoloPc.ChaveMinima) return $"A chave tem pelo menos {ProtocoloPc.ChaveMinima} caracteres. Copie a que está no servidor.";
        }
        var novo = new Dados { Ativo = ativo, Endereco = endereco, Chave = chave };
        try { File.WriteAllText(Arquivo, JsonSerializer.Serialize(novo, Json)); }
        catch (Exception e) { return $"Não consegui salvar: {e.Message}"; }
        Cfg = novo;
        Reiniciar();
        return null;
    }

    private static void Reiniciar()
    {
        lock (Trava)
        {
            _parar?.Cancel();
            _parar = null;
            var (uri, erro) = EnderecoServidor.Ler(Cfg.Endereco, ProtocoloPc.Caminho);
            if (!Cfg.Ativo || uri == null)
            {
                if (Cfg.Ativo) Log.Write($"servidor: {erro}");
                Mudar(Situacao.Desligado);
                return;
            }
            var parar = _parar = new CancellationTokenSource();
            string chave = Cfg.Chave;
            Task.Run(() => Manter(uri, chave, parar.Token));
        }
    }

    private static void Cutucar()
    {
        try { if (Acordar.CurrentCount == 0) Acordar.Release(); }
        catch (SemaphoreFullException) { /* outro aviso chegou junto */ }
    }

    /// <summary>Só a mudança vai para o log: com o servidor desligado, as tentativas o encheriam.</summary>
    private static void Mudar(Situacao s, string detalhe = "")
    {
        if (Agora == s) return;
        Agora = s;
        if (s != Situacao.Conectando) Log.Write($"servidor: {Texto(s)}{(detalhe.Length > 0 ? $" ({detalhe})" : "")}");
        Bus.Notify();
    }

    public static string Texto(Situacao s) => s switch
    {
        Situacao.Conectado => "conectado",
        Situacao.Conectando => "conectando…",
        Situacao.ChaveRecusada => "o servidor recusou a chave",
        Situacao.SemServidor => "servidor não responde; tentando de novo",
        _ => "desligado",
    };

    private static async Task Manter(Uri uri, string chave, CancellationToken parar)
    {
        int falhas = 0;
        Mudar(Situacao.Conectando);
        while (!parar.IsCancellationRequested)
        {
            long inicio = 0;
            using var ws = new ClientWebSocket();
            try
            {
                ws.Options.SetRequestHeader(ProtocoloPc.CabecalhoChave, chave);
                ws.Options.CollectHttpResponseDetails = true;
                ws.Options.Proxy = null;     // o servidor é da casa
                // sem resposta ao ping, a conexão é dada como morta em até 30 s
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                ws.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);
                using (var limite = CancellationTokenSource.CreateLinkedTokenSource(parar))
                {
                    limite.CancelAfter(TimeSpan.FromSeconds(10));
                    await ws.ConnectAsync(uri, limite.Token);
                }
                inicio = Environment.TickCount64;
                Mudar(Situacao.Conectado);
                await Atender(ws, parar);
                if (!parar.IsCancellationRequested) Mudar(Situacao.SemServidor, "o servidor encerrou a conexão");
            }
            catch (Exception) when (parar.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                bool recusada = ws.HttpStatusCode == HttpStatusCode.Unauthorized;
                Mudar(recusada ? Situacao.ChaveRecusada : Situacao.SemServidor, recusada ? "" : e.Message);
            }
            // conexão que cai logo depois de abrir também conta como falha: dois PCs com a mesma chave se derrubariam sem parar
            falhas = inicio != 0 && Environment.TickCount64 - inicio > ConexaoEstavel.TotalMilliseconds ? 0 : falhas + 1;
            try { if (await Acordar.WaitAsync(EnderecoServidor.Espera(falhas), parar)) await Task.Delay(1000, parar); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static async Task Atender(ClientWebSocket ws, CancellationToken parar)
    {
        var envio = new SemaphoreSlim(1, 1);
        var vagas = new SemaphoreSlim(MaxSimultaneos, MaxSimultaneos);
        while (await ProtocoloPc.ReceberAsync(ws, parar) is { } m)
        {
            if (m.Pedido is not { } pedido) continue;
            await vagas.WaitAsync(parar);
            _ = Task.Run(async () =>
            {
                try
                {
                    var resposta = ApiBridge.Executar(pedido);
                    await envio.WaitAsync(parar);
                    try
                    {
                        using var limite = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        await ProtocoloPc.EnviarAsync(ws, new MensagemPc(m.Id, Resposta: resposta), limite.Token);
                    }
                    finally { envio.Release(); }
                }
                // o comando já foi executado; quem percebe a queda e reconecta é a leitura
                catch (Exception e) { Log.Write($"servidor: não consegui responder {pedido.Comando} ({e.Message})"); }
                finally { vagas.Release(); }
            });
        }
    }
}
