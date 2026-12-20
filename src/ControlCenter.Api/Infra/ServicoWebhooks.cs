using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ControlCenter.Contracts;
using Microsoft.Extensions.Options;

namespace ControlCenter.Api.Infra;

public sealed class DestinoWebhook
{
    public string Url { get; set; } = "";
    public string Segredo { get; set; } = "";
    /// <summary>Opcional: lista de ações (ex.: "AplicarCena", "AjustarTv"). Vazio = recebe todas.</summary>
    public List<string>? Eventos { get; set; }
}

public sealed class OpcoesWebhooks
{
    public const string Secao = "Webhooks";
    public List<DestinoWebhook> Destinos { get; set; } = [];
}

/// <summary>
/// Despacha eventos do BarramentoEventos para URLs configuradas, com assinatura HMAC-SHA256
/// e retry com backoff curto (sem broker externo: Channel&lt;T&gt; em memória).
/// </summary>
public sealed class ServicoWebhooks(
    BarramentoEventos barramento,
    IOptions<OpcoesWebhooks> opcoes,
    IHttpClientFactory httpFactory,
    ILogger<ServicoWebhooks> log) : BackgroundService
{
    private static readonly TimeSpan[] Atrasos = [TimeSpan.Zero, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2)];

    public static string Assinar(string payload, string segredo)
    {
        var key = Encoding.UTF8.GetBytes(segredo);
        var data = Encoding.UTF8.GetBytes(payload);
        return "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(key, data));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var (id, reader) = barramento.Inscrever(capacidade: 128);
        try
        {
            await foreach (var evento in reader.ReadAllAsync(stoppingToken))
            {
                var destinos = opcoes.Value.Destinos;
                if (destinos.Count == 0) continue;

                var payload = JsonSerializer.Serialize(evento, ProtocoloPonte.Json);
                foreach (var destino in destinos)
                {
                    if (string.IsNullOrWhiteSpace(destino.Url)) continue;
                    if (destino.Eventos is { Count: > 0 } filtro &&
                        !filtro.Contains(evento.Acao, StringComparer.OrdinalIgnoreCase))
                        continue;

                    _ = EnviarAsync(destino, evento.Acao, payload, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            barramento.Cancelar(id);
        }
    }

    private async Task EnviarAsync(DestinoWebhook destino, string acao, string payload, CancellationToken ct)
    {
        var client = httpFactory.CreateClient("webhooks");
        client.Timeout = TimeSpan.FromSeconds(5);

        for (int tentativa = 0; tentativa < Atrasos.Length; tentativa++)
        {
            try
            {
                if (Atrasos[tentativa] > TimeSpan.Zero)
                    await Task.Delay(Atrasos[tentativa], ct);

                using var req = new HttpRequestMessage(HttpMethod.Post, destino.Url)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                };
                req.Headers.Add("X-ControlCenter-Event", acao);
                if (!string.IsNullOrEmpty(destino.Segredo))
                    req.Headers.Add("X-ControlCenter-Signature", Assinar(payload, destino.Segredo));

                using var res = await client.SendAsync(req, ct);
                if (res.IsSuccessStatusCode) return;
                log.LogWarning("Webhook {Url} respondeu {Status} (tentativa {N})", destino.Url, (int)res.StatusCode, tentativa + 1);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                log.LogWarning(e, "Webhook {Url} falhou (tentativa {N})", destino.Url, tentativa + 1);
            }
        }
    }
}
