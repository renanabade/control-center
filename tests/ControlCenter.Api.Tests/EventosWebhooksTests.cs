using System.Net;
using System.Net.Http.Json;
using ControlCenter.Api.Infra;
using ControlCenter.Contracts;
using Xunit;

namespace ControlCenter.Api.Tests;

public sealed class EventosWebhooksTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sse_envia_estado_inicial_e_evento_apos_comando()
    {
        await using var api = new ApiFactory();
        var c = await api.ClienteLogadoAsync();

        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/eventos");
        using var res = await c.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/event-stream", res.Content.Headers.ContentType?.MediaType);

        await using var stream = await res.Content.ReadAsStreamAsync(Ct);
        using var reader = new StreamReader(stream);

        var linha1 = await reader.ReadLineAsync(Ct);
        var linha2 = await reader.ReadLineAsync(Ct);
        Assert.Equal("event: estado", linha1);
        Assert.StartsWith("data: ", linha2);
        await reader.ReadLineAsync(Ct); // linha em branco

        // Dispara um comando e confirma que o evento chega pelo SSE
        var put = await c.PutAsJsonAsync("/api/v1/aparencia/tema", new AjusteTema("claro"), Ct);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var evLinha = await reader.ReadLineAsync(Ct);
        var dataLinha = await reader.ReadLineAsync(Ct);
        Assert.Equal("event: comando", evLinha);
        Assert.Contains("DefinirTema", dataLinha);
    }

    [Fact]
    public void Webhook_assina_payload_com_hmac_sha256()
    {
        var sig1 = ServicoWebhooks.Assinar("{\"acao\":\"AplicarCena\"}", "segredo");
        var sig2 = ServicoWebhooks.Assinar("{\"acao\":\"AplicarCena\"}", "segredo");
        var sig3 = ServicoWebhooks.Assinar("{\"acao\":\"AplicarCena\"}", "outro");

        Assert.StartsWith("sha256=", sig1);
        Assert.Equal(7 + 64, sig1.Length);
        Assert.Equal(sig1, sig2);
        Assert.NotEqual(sig1, sig3);
    }
}
