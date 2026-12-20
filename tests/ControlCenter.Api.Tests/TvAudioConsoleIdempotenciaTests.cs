using System.Net;
using System.Net.Http.Json;
using ControlCenter.Api.Endpoints;
using ControlCenter.Contracts;
using Xunit;

namespace ControlCenter.Api.Tests;

public sealed class TvAudioConsoleIdempotenciaTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Tv_liga_ativa_modo_so_tv_e_valida()
    {
        await using var api = new ApiFactory();
        var c = await api.ClienteLogadoAsync();

        var inicial = await c.GetFromJsonAsync<EstadoTv>("/api/v1/dispositivos/tv", Ct);
        Assert.NotNull(inicial);
        Assert.False(inicial.TelaLigada);

        var r = await c.PutAsJsonAsync("/api/v1/dispositivos/tv", new AjusteTv(true, true), Ct);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var tv = await r.Content.ReadFromJsonAsync<EstadoTv>(Ct);
        Assert.True(tv!.TelaLigada);
        Assert.True(tv.ModoSoTv);

        var invalido = await c.PutAsJsonAsync("/api/v1/dispositivos/tv", new AjusteTv(null, null), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalido.StatusCode);
    }

    [Fact]
    public async Task Audio_troca_saida_avanca_e_valida()
    {
        await using var api = new ApiFactory();
        var c = await api.ClienteLogadoAsync();

        var inicial = await c.GetFromJsonAsync<EstadoAudio>("/api/v1/dispositivos/audio", Ct);
        Assert.NotNull(inicial);
        Assert.Equal("Notebook", inicial.SaidaAtual);

        var r1 = await c.PutAsJsonAsync("/api/v1/dispositivos/audio", new AjusteAudio("Echo Dot", null), Ct);
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        Assert.Equal("Echo Dot", (await r1.Content.ReadFromJsonAsync<EstadoAudio>(Ct))!.SaidaAtual);

        var r2 = await c.PutAsJsonAsync("/api/v1/dispositivos/audio", new AjusteAudio(null, true), Ct);
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
        Assert.Equal("JBL", (await r2.Content.ReadFromJsonAsync<EstadoAudio>(Ct))!.SaidaAtual);

        Assert.Equal(HttpStatusCode.NotFound,
            (await c.PutAsJsonAsync("/api/v1/dispositivos/audio", new AjusteAudio("Inexistente", null), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await c.PutAsJsonAsync("/api/v1/dispositivos/audio", new AjusteAudio("Echo Dot", true), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await c.PutAsJsonAsync("/api/v1/dispositivos/audio", new AjusteAudio(null, null), Ct)).StatusCode);
    }

    [Fact]
    public async Task Console_abre_xbox_steam_alterna_sai_e_valida()
    {
        await using var api = new ApiFactory();
        var c = await api.ClienteLogadoAsync();
        const string rota = "/api/v1/dispositivos/console";

        var xbox = await (await c.PostAsJsonAsync(rota, new AjusteConsole("xbox", true), Ct))
            .Content.ReadFromJsonAsync<EstadoTv>(Ct);
        Assert.Equal(("xbox", true, true), (xbox!.LauncherAtivo, xbox.TelaLigada, xbox.ModoSoTv));

        var alternado = await (await c.PostAsJsonAsync(rota, new AjusteConsole("alternar", true), Ct))
            .Content.ReadFromJsonAsync<EstadoTv>(Ct);
        Assert.Equal("steam", alternado!.LauncherAtivo);

        var saiu = await (await c.PostAsJsonAsync(rota, new AjusteConsole("sair", true), Ct))
            .Content.ReadFromJsonAsync<EstadoTv>(Ct);
        Assert.Equal(("nenhum", false), (saiu!.LauncherAtivo, saiu.ModoSoTv));

        Assert.Equal(HttpStatusCode.BadRequest,
            (await c.PostAsJsonAsync(rota, new AjusteConsole("epic", true), Ct)).StatusCode);
    }

    [Fact]
    public async Task Idempotency_key_reproduz_resposta_sem_duplicar_historico()
    {
        await using var api = new ApiFactory();
        var c = await api.ClienteLogadoAsync();

        var req1 = new HttpRequestMessage(HttpMethod.Put, "/api/v1/dispositivos/audio")
        {
            Content = JsonContent.Create(new AjusteAudio(null, true)),
        };
        req1.Headers.Add("Idempotency-Key", "alexa-req-001");
        var r1 = await c.SendAsync(req1, Ct);
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        Assert.False(r1.Headers.Contains("Idempotency-Replayed"));
        var a1 = await r1.Content.ReadFromJsonAsync<EstadoAudio>(Ct);
        Assert.Equal("Echo Dot", a1!.SaidaAtual);

        // Segunda chamada com mesma chave NÃO deve avançar para JBL nem duplicar histórico
        var req2 = new HttpRequestMessage(HttpMethod.Put, "/api/v1/dispositivos/audio")
        {
            Content = JsonContent.Create(new AjusteAudio(null, true)),
        };
        req2.Headers.Add("Idempotency-Key", "alexa-req-001");
        var r2 = await c.SendAsync(req2, Ct);
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
        Assert.True(r2.Headers.Contains("Idempotency-Replayed"));
        var a2 = await r2.Content.ReadFromJsonAsync<EstadoAudio>(Ct);
        Assert.Equal("Echo Dot", a2!.SaidaAtual);

        var hist = await c.GetFromJsonAsync<PaginaHistorico>("/api/v1/historico", Ct);
        Assert.Equal(1, hist!.Total);
    }
}
