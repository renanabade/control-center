using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using ControlCenter.Contracts;
using Microsoft.Extensions.Options;

namespace ControlCenter.Api.Ponte;

/// <summary>
/// Fala com o app do PC pela conexão que ele abriu. Só a mais nova vale: quando o PC dorme ou troca de rede, ele reconecta
/// antes de o servidor notar que a anterior morreu.
/// </summary>
public sealed class PonteWebSocket(IOptions<OpcoesPonte> opcoes, ILogger<PonteWebSocket> log) : IPonte
{
    private static readonly TimeSpan LimiteEnvio = TimeSpan.FromSeconds(5);
    private const string Caiu = "A conexão com o PC caiu durante o comando.";

    private sealed class Conexao(WebSocket ws)
    {
        public WebSocket Ws => ws;
        public SemaphoreSlim Vez { get; } = new(1, 1);
        public ConcurrentDictionary<string, TaskCompletionSource<RespostaPonte>> Pendentes { get; } = new();
        public volatile bool Encerrada;
    }

    private Conexao? _atual;

    public bool Conectado => Volatile.Read(ref _atual) != null;

    public async Task<RespostaPonte> EnviarAsync(PedidoPonte pedido, CancellationToken ct)
    {
        if (Volatile.Read(ref _atual) is not { } c)
            throw new PonteException(ErrosPonte.Indisponivel, "O PC não está conectado ao servidor.");

        string id = Guid.NewGuid().ToString("N");
        var espera = new TaskCompletionSource<RespostaPonte>(TaskCreationOptions.RunContinuationsAsynchronously);
        c.Pendentes[id] = espera;
        try
        {
            // encerrou entre pegar a conexão e entrar na lista: ninguém mais avisaria esta espera
            if (c.Encerrada) throw new PonteException(ErrosPonte.Indisponivel, Caiu);
            await c.Vez.WaitAsync(ct);
            try
            {
                // sem o token de quem pediu: cancelar no meio do envio derrubaria a conexão para todos os outros
                using var limite = new CancellationTokenSource(LimiteEnvio);
                await ProtocoloPc.EnviarAsync(c.Ws, new MensagemPc(id, Pedido: pedido), limite.Token);
            }
            finally { c.Vez.Release(); }
            return await espera.Task.WaitAsync(TimeSpan.FromMilliseconds(opcoes.Value.TimeoutComandoMs), ct);
        }
        catch (TimeoutException)
        {
            throw new PonteException(ErrosPonte.Indisponivel, "O PC demorou demais para responder.");
        }
        catch (Exception e) when (!ct.IsCancellationRequested
            && e is WebSocketException or IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            throw new PonteException(ErrosPonte.Indisponivel, Caiu);
        }
        finally { c.Pendentes.TryRemove(id, out _); }
    }

    /// <summary>Dura enquanto o PC estiver conectado.</summary>
    public async Task AtenderAsync(WebSocket ws, CancellationToken ct)
    {
        var c = new Conexao(ws);
        var anterior = Interlocked.Exchange(ref _atual, c);
        anterior?.Ws.Abort();
        log.LogInformation("PC conectado{Troca}", anterior == null ? "" : ", no lugar da conexão anterior");
        try
        {
            while (await ProtocoloPc.ReceberAsync(ws, ct) is { } m)
                if (m.Resposta is { } r && c.Pendentes.TryRemove(m.Id, out var espera)) espera.TrySetResult(r);
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, ct);
        }
        catch (Exception e) when (e is WebSocketException or IOException or InvalidDataException or OperationCanceledException or ObjectDisposedException)
        {
            log.LogDebug("Conexão do PC interrompida: {Motivo}", e.Message);
        }
        finally
        {
            c.Encerrada = true;
            if (Interlocked.CompareExchange(ref _atual, null, c) == c) log.LogInformation("PC desconectado");
            foreach (var espera in c.Pendentes.Values)
                espera.TrySetException(new PonteException(ErrosPonte.Indisponivel, Caiu));
        }
    }
}

public static class PcEndpoints
{
    /// <summary>
    /// Só existe com Ponte:Modo=WebSocket. Não usa o login: a chave é do PC, não vence e serve só para esta rota, então quem
    /// a tiver não ganha o resto da API.
    /// </summary>
    public static void MapPc(this WebApplication app)
    {
        var o = app.Services.GetRequiredService<IOptions<OpcoesPonte>>().Value;
        if (!o.EhWebSocket) return;
        if (o.ChavePc.Trim().Length < ProtocoloPc.ChaveMinima)
            throw new InvalidOperationException($"Ponte:ChavePc precisa de pelo menos {ProtocoloPc.ChaveMinima} caracteres.");
        byte[] certa = SHA256.HashData(Encoding.UTF8.GetBytes(o.ChavePc.Trim()));

        app.UseWebSockets(new WebSocketOptions
        {
            // o PC que dorme não se despede: sem estes pings, os comandos esperariam por ele até o limite
            KeepAliveInterval = TimeSpan.FromSeconds(15),
            KeepAliveTimeout = TimeSpan.FromSeconds(10),
        });
        app.MapGet(ProtocoloPc.Caminho, async (HttpContext http, PonteWebSocket ponte, IHostApplicationLifetime vida) =>
        {
            byte[] dada = SHA256.HashData(Encoding.UTF8.GetBytes(http.Request.Headers[ProtocoloPc.CabecalhoChave].ToString()));
            if (!CryptographicOperations.FixedTimeEquals(certa, dada)) return Results.Unauthorized();
            if (!http.WebSockets.IsWebSocketRequest) return Results.BadRequest();
            using var ws = await http.WebSockets.AcceptWebSocketAsync();
            // ApplicationStopping: a conexão aberta não pode segurar o desligamento do servidor
            using var fim = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, vida.ApplicationStopping);
            await ponte.AtenderAsync(ws, fim.Token);
            return Results.Empty;
        }).AllowAnonymous().ExcludeFromDescription();
    }
}
