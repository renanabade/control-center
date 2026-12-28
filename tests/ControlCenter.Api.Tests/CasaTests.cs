using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControlCenter.Api.Casa;
using ControlCenter.Aparelhos;
using ControlCenter.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ControlCenter.Api.Tests;

/// <summary>Uma lâmpada Tuya 3.3 de mentira, falando o protocolo de verdade. Cada uma tem o próprio endereço 127.x.</summary>
public sealed class LampadaFalsa : IDisposable
{
    public const string Chave = "0123456789abcdef";
    private readonly TcpListener _escuta;
    public JsonObject Dps { get; } = new() { ["20"] = false, ["21"] = "white", ["22"] = 700, ["23"] = 300, ["24"] = "001e03e803e8", ["26"] = 0 };
    public ConcurrentQueue<string> Controles { get; } = new();

    public LampadaFalsa(string ip)
    {
        _escuta = new TcpListener(IPAddress.Parse(ip), 6668);
        _escuta.Start();
        _ = Task.Run(async () =>
        {
            try { while (true) Atender(await _escuta.AcceptTcpClientAsync()); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        });
    }

    private void Atender(TcpClient cliente)
    {
        using var _ = cliente;
        var s = cliente.GetStream();
        var cabeca = new byte[16];
        s.ReadExactly(cabeca);
        uint cmd = BinaryPrimitives.ReadUInt32BigEndian(cabeca.AsSpan(8));
        var resto = new byte[BinaryPrimitives.ReadUInt32BigEndian(cabeca.AsSpan(12))];
        s.ReadExactly(resto);
        var cifrado = resto.AsSpan(cmd == Tuya.CmdControl ? 15 : 0, resto.Length - 8 - (cmd == Tuya.CmdControl ? 15 : 0)).ToArray();
        var pedido = JsonNode.Parse(Tuya.Decrypt(cifrado, Encoding.UTF8.GetBytes(Chave)))!;

        byte[] corpo = [];
        if (cmd == Tuya.CmdControl)
        {
            Controles.Enqueue(pedido["dps"]!.ToJsonString());
            foreach (var kv in pedido["dps"]!.AsObject()) Dps[kv.Key] = kv.Value!.DeepClone();
        }
        else
        {
            using var aes = Aes.Create();
            aes.Key = Encoding.UTF8.GetBytes(Chave);
            corpo = aes.EncryptEcb(Encoding.UTF8.GetBytes(new JsonObject { ["dps"] = Dps.DeepClone() }.ToJsonString()), PaddingMode.PKCS7);
        }
        var resposta = new byte[16 + 4 + corpo.Length + 8];     // com o código de retorno zero; o app não confere o CRC
        BinaryPrimitives.WriteUInt32BigEndian(resposta, 0x55AA);
        BinaryPrimitives.WriteUInt32BigEndian(resposta.AsSpan(8), cmd);
        BinaryPrimitives.WriteUInt32BigEndian(resposta.AsSpan(12), (uint)(4 + corpo.Length + 8));
        corpo.CopyTo(resposta, 20);
        s.Write(resposta);
    }

    public void Dispose() => _escuta.Stop();
}

public sealed class CasaTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Fora da rede nas primeiras tentativas, como a TV acordando.</summary>
    private sealed class RokuDormindo(int falhas) : HttpMessageHandler
    {
        public int Tentativas;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            ++Tentativas <= falhas ? throw new HttpRequestException("sem rota") : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }

    private static ApiFactory ComTvQueDorme(RokuDormindo roku) => new()
    {
        Config = new() { ["Ponte:Modo"] = "Nenhuma", ["Casa:RokuIp"] = "10.0.0.9", ["Casa:RokuMac"] = "00:00:00:00:00:01" },
        Servicos = s => s.AddHttpClient(TvCasa.Cliente).ConfigurePrimaryHttpMessageHandler(() => roku),
    };

    [Fact]
    public async Task Ligar_insiste_ate_a_tv_acordar()
    {
        var roku = new RokuDormindo(2);
        await using var api = ComTvQueDorme(roku);
        var c = await api.ClienteLogadoAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/v1/casa/tv", new ComandoTvCasa("ligar"), Ct)).StatusCode);
        Assert.Equal(3, roku.Tentativas);
    }

    [Fact]
    public async Task Tv_que_nao_acorda_desiste_antes_da_alexa()
    {
        await using var api = ComTvQueDorme(new RokuDormindo(1000));
        var c = await api.ClienteLogadoAsync();
        var inicio = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await c.PostAsJsonAsync("/api/v1/casa/tv", new ComandoTvCasa("ligar"), Ct)).StatusCode);
        Assert.InRange(inicio.Elapsed.TotalSeconds, 4, 6.4);
    }

    [Theory]
    [InlineData("a4:29:00:00:00:01", true)]
    [InlineData("a4-29-00-00-00-01", true)]
    [InlineData("", false)]
    [InlineData("a4:29", false)]
    [InlineData("zz:29:00:00:00:01", false)]
    public void Mac_e_pacote_de_wake_on_lan(string mac, bool valido)
    {
        var bytes = TvCasa.LerMac(mac);
        Assert.Equal(valido, bytes != null);
        if (bytes == null) return;
        var p = TvCasa.PacoteWol(bytes);
        Assert.Equal(102, p.Length);
        Assert.All(p[..6], b => Assert.Equal(0xFF, b));
        Assert.Equal(bytes, p[^6..]);
    }

    private sealed class RokuFalsa(HttpStatusCode status) : HttpMessageHandler
    {
        public readonly ConcurrentQueue<string> Pedidos = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Pedidos.Enqueue($"{r.Method} {r.RequestUri}");
            return status == 0 ? throw new HttpRequestException("sem rota") : Task.FromResult(new HttpResponseMessage(status));
        }
    }

    /// <summary>O servidor sem PC: é assim que ele roda no Debian.</summary>
    private static ApiFactory Servidor(params string[] ips)
    {
        var api = new ApiFactory { Config = new() { ["Ponte:Modo"] = "Nenhuma", ["Casa:Lampadas"] = "true" } };
        Directory.CreateDirectory(api.Pasta);
        File.WriteAllText(Path.Combine(api.Pasta, "lamp_config.json"), JsonSerializer.Serialize(new
        {
            lampadas = ips.Select((ip, i) => new { id = $"teste-{ip}", nome = $"L{i}", ip, local_key = LampadaFalsa.Chave, version = 3.3 }),
        }));
        return api;
    }

    [Fact]
    public async Task Lampada_funciona_sem_o_PC_e_ligar_mantem_o_ultimo_estado()
    {
        using var lampada = new LampadaFalsa("127.0.10.1");
        await using var api = Servidor("127.0.10.1");
        var c = await api.ClienteLogadoAsync();

        var r = await c.PutAsJsonAsync("/api/v1/dispositivos/lampada/energia", new AjusteEnergia(true), Ct);
        var e = await r.Content.ReadFromJsonAsync<EstadoLampada>(Ct);
        Assert.True(e!.Ligada && e.Online);
        Assert.Equal((70, 30), (e.Brilho, e.Temperatura));
        Assert.Equal("{\"20\":true,\"26\":0}", Assert.Single(lampada.Controles));

        Assert.True((await c.GetFromJsonAsync<EstadoLampada>("/api/v1/dispositivos/lampada", Ct))!.Ligada);
        // o que é do PC falha na hora, com o motivo
        var tela = await c.PutAsJsonAsync("/api/v1/aparencia/tema", new AjusteTema("escuro"), Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, tela.StatusCode);
        Assert.Contains("PC não está conectado", (await tela.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Ajuste_nao_acende_lampada_apagada_e_troca_entre_branco_e_cor()
    {
        using var lampada = new LampadaFalsa("127.0.10.2");
        await using var api = Servidor("127.0.10.2");
        var c = await api.ClienteLogadoAsync();
        const string rota = "/api/v1/dispositivos/lampada";

        Assert.Equal(HttpStatusCode.Conflict, (await c.PatchAsJsonAsync(rota, new AjusteLampada(10, null, null, null), Ct)).StatusCode);
        Assert.Empty(lampada.Controles);

        lampada.Dps["20"] = true;
        await c.PatchAsJsonAsync(rota, new AjusteLampada(10, null, null, null), Ct);
        Assert.Equal("{\"21\":\"white\",\"22\":100,\"23\":300}", lampada.Controles.Last());
        await c.PatchAsJsonAsync(rota, new AjusteLampada(50, null, 240, 1000), Ct);
        Assert.Equal("{\"21\":\"colour\",\"24\":\"00f003e801f4\"}", lampada.Controles.Last());
        await c.PutAsJsonAsync(rota + "/timer", new AjusteTimer(5), Ct);
        Assert.Equal("{\"26\":300}", lampada.Controles.Last());
    }

    [Fact]
    public async Task Uma_lampada_sem_energia_nao_impede_a_outra()
    {
        using var lampada = new LampadaFalsa("127.0.10.3");
        await using var api = Servidor("127.0.10.4", "127.0.10.3");     // na .4 não há ninguém
        var c = await api.ClienteLogadoAsync();
        var relogio = System.Diagnostics.Stopwatch.StartNew();
        var r = await c.PutAsJsonAsync("/api/v1/dispositivos/lampada/energia", new AjusteEnergia(true), Ct);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Single(lampada.Controles);
        Assert.True(relogio.Elapsed < TimeSpan.FromSeconds(6.5), $"levou {relogio.Elapsed}");
    }

    [Fact]
    public async Task Sem_arquivo_de_lampadas_diz_o_que_falta()
    {
        await using var api = new ApiFactory { Config = new() { ["Ponte:Modo"] = "Nenhuma", ["Casa:Lampadas"] = "true" } };
        var c = await api.ClienteLogadoAsync();
        var r = await c.GetAsync("/api/v1/dispositivos/lampada", Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Contains("configuradas", (await r.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("ligar", "keypress/PowerOn")]
    [InlineData("pc", "launch/tvinput.hdmi2")]
    [InlineData("volume_menos", "keypress/VolumeDown")]
    public async Task Botao_da_TV_vai_direto_para_ela(string acao, string caminho)
    {
        var roku = new RokuFalsa(HttpStatusCode.OK);
        await using var api = ComTv(roku);
        var r = await (await api.ClienteLogadoAsync()).PostAsJsonAsync("/api/v1/casa/tv", new ComandoTvCasa(acao), Ct);
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        Assert.Equal($"POST http://10.0.0.9:8060/{caminho}", Assert.Single(roku.Pedidos));
    }

    [Fact]
    public async Task TV_que_nao_responde_ou_acao_invalida_da_o_erro_certo()
    {
        await using var api = ComTv(new RokuFalsa(0));
        var c = await api.ClienteLogadoAsync();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await c.PostAsJsonAsync("/api/v1/casa/tv", new ComandoTvCasa("ligar"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/v1/casa/tv", new ComandoTvCasa("explodir"), Ct)).StatusCode);
    }

    private static ApiFactory ComTv(RokuFalsa roku) => new()
    {
        Config = new() { ["Ponte:Modo"] = "Nenhuma", ["Casa:RokuIp"] = "10.0.0.9" },
        Servicos = s => s.AddHttpClient(TvCasa.Cliente).ConfigurePrimaryHttpMessageHandler(() => roku),
    };
}
