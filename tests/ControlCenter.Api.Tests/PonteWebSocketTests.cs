using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using ControlCenter.Api.Ponte;
using ControlCenter.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ControlCenter.Api.Tests;

/// <summary>A API inteira com um WebSocket de verdade, e o teste fazendo o papel do app do PC.</summary>
public sealed class PonteWebSocketTests
{
    private const string Chave = "chave-do-pc-so-para-os-testes-1234567890";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ApiFactory Api(int comandoMs = 5000) => new()
    {
        Config = { ["Ponte:Modo"] = "WebSocket", ["Ponte:ChavePc"] = Chave, ["Ponte:TimeoutComandoMs"] = comandoMs.ToString() },
    };

    private static async Task<WebSocket> Conectar(ApiFactory api, string chave = Chave)
    {
        var ponte = api.Services.GetRequiredService<PonteWebSocket>();
        var cliente = api.Server.CreateWebSocketClient();
        cliente.ConfigureRequest = r => r.Headers[ProtocoloPc.CabecalhoChave] = chave;
        var ws = await cliente.ConnectAsync(new Uri(api.Server.BaseAddress, ProtocoloPc.Caminho), Ct);
        await Ate(() => ponte.Conectado);
        return ws;
    }

    private static async Task Ate(Func<bool> condicao)
    {
        for (int i = 0; i < 200 && !condicao(); i++) await Task.Delay(10, Ct);
        Assert.True(condicao());
    }

    private static RespostaPonte Ok(object dados) => new(true, JsonSerializer.SerializeToElement(dados, ProtocoloPonte.Json));

    private static Task<bool> Ping(ApiFactory api) => api.Services.GetRequiredService<IPonte>().PedirAsync<bool>(ComandosPonte.Ping, null, Ct);

    [Fact]
    public async Task Comando_http_vai_ao_pc_e_a_resposta_volta()
    {
        await using var api = Api();
        using var pc = await Conectar(api);
        var http = await api.ClienteLogadoAsync();
        var pedido = http.PutAsJsonAsync("/api/v1/dispositivos/audio", new AjusteAudio("Fone", null), Ct);
        var m = (await ProtocoloPc.ReceberAsync(pc, Ct))!;
        Assert.Equal(ComandosPonte.Audio, m.Pedido!.Comando);
        Assert.Equal("Fone", m.Pedido.Dados!.Value.Deserialize<AjusteAudio>(ProtocoloPonte.Json)!.Saida);
        await ProtocoloPc.EnviarAsync(pc, new MensagemPc(m.Id, Resposta: Ok(new EstadoAudio(true, "Fone de ouvido à parte", ["Fone"]))), Ct);
        var r = await pedido;
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("Fone de ouvido à parte", (await r.Content.ReadFromJsonAsync<EstadoAudio>(Ct))!.SaidaAtual);
    }

    [Fact]
    public async Task Respostas_fora_de_ordem_chegam_a_quem_pediu()
    {
        await using var api = Api();
        using var pc = await Conectar(api);
        var ponte = api.Services.GetRequiredService<PonteWebSocket>();
        var a = ponte.PedirAsync<string>("a", null, Ct);
        var b = ponte.PedirAsync<string>("b", null, Ct);
        var m1 = (await ProtocoloPc.ReceberAsync(pc, Ct))!;
        var m2 = (await ProtocoloPc.ReceberAsync(pc, Ct))!;
        await ProtocoloPc.EnviarAsync(pc, new MensagemPc("de-ninguem", Resposta: Ok("x")), Ct);
        await ProtocoloPc.EnviarAsync(pc, new MensagemPc(m2.Id, Resposta: Ok("eco " + m2.Pedido!.Comando)), Ct);
        await ProtocoloPc.EnviarAsync(pc, new MensagemPc(m1.Id, Resposta: Ok("eco " + m1.Pedido!.Comando)), Ct);
        Assert.Equal("eco a", await a);
        Assert.Equal("eco b", await b);
    }

    [Theory]
    [InlineData("")]
    [InlineData("chave-errada-com-tamanho-suficiente-12345")]
    public async Task Sem_a_chave_certa_nao_conecta(string chave)
    {
        await using var api = Api();
        var http = api.CreateClient();
        if (chave.Length > 0) http.DefaultRequestHeaders.Add(ProtocoloPc.CabecalhoChave, chave);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(ProtocoloPc.Caminho, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_rota_nao_existe_nos_outros_modos()
    {
        await using var api = new ApiFactory();
        Assert.Equal(HttpStatusCode.NotFound, (await api.CreateClient().GetAsync(ProtocoloPc.Caminho, Ct)).StatusCode);
    }

    [Fact]
    public async Task Chave_curta_impede_a_api_de_subir()
    {
        await using var api = new ApiFactory { Config = { ["Ponte:Modo"] = "WebSocket", ["Ponte:ChavePc"] = "curta" } };
        Assert.ThrowsAny<Exception>(() => api.CreateClient());
    }

    [Fact]
    public async Task Sem_o_pc_a_falha_e_na_hora()
    {
        await using var api = Api();
        var e = await Assert.ThrowsAsync<PonteException>(() => Ping(api));
        Assert.Equal(503, e.StatusHttp);
        Assert.Contains("não está conectado", e.Message);
    }

    [Fact]
    public async Task Pc_que_cai_no_meio_do_comando_vira_indisponivel()
    {
        await using var api = Api(comandoMs: 20000);
        var pc = await Conectar(api);
        var pedido = Ping(api);
        await ProtocoloPc.ReceberAsync(pc, Ct);
        pc.Abort();
        var e = await Assert.ThrowsAsync<PonteException>(() => pedido.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.Contains("caiu", e.Message);
        await Ate(() => !api.Services.GetRequiredService<PonteWebSocket>().Conectado);
    }

    [Fact]
    public async Task Pc_travado_nao_prende_o_comando_nem_a_conexao()
    {
        await using var api = Api(comandoMs: 200);
        using var pc = await Conectar(api);
        var e = await Assert.ThrowsAsync<PonteException>(() => Ping(api));
        Assert.Contains("demorou", e.Message);
        await ProtocoloPc.ReceberAsync(pc, Ct);
        Assert.True(api.Services.GetRequiredService<PonteWebSocket>().Conectado);
    }

    [Fact]
    public async Task Quem_desiste_de_esperar_nao_derruba_a_conexao()
    {
        await using var api = Api();
        using var pc = await Conectar(api);
        using var desistir = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            api.Services.GetRequiredService<IPonte>().PedirAsync<bool>(ComandosPonte.Ping, null, desistir.Token));
        await ProtocoloPc.ReceberAsync(pc, Ct);
        var outro = Ping(api);
        var m = (await ProtocoloPc.ReceberAsync(pc, Ct))!;
        await ProtocoloPc.EnviarAsync(pc, new MensagemPc(m.Id, Resposta: Ok(true)), Ct);
        Assert.True(await outro);
    }

    [Fact]
    public async Task A_conexao_nova_toma_o_lugar_da_antiga()
    {
        await using var api = Api();
        using var antiga = await Conectar(api);
        using var nova = await Conectar(api);
        await Assert.ThrowsAnyAsync<Exception>(async () => { if (await ProtocoloPc.ReceberAsync(antiga, Ct) == null) throw new IOException(); });
        var pedido = Ping(api);
        var m = (await ProtocoloPc.ReceberAsync(nova, Ct))!;
        await ProtocoloPc.EnviarAsync(nova, new MensagemPc(m.Id, Resposta: Ok(true)), Ct);
        Assert.True(await pedido);
    }

    [Fact]
    public async Task Mensagem_invalida_encerra_a_conexao()
    {
        await using var api = Api();
        using var pc = await Conectar(api);
        await pc.SendAsync(Encoding.UTF8.GetBytes("isto não é JSON"), WebSocketMessageType.Text, true, Ct);
        await Ate(() => !api.Services.GetRequiredService<PonteWebSocket>().Conectado);
    }
}
