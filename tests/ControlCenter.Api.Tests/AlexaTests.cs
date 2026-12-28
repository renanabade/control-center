using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControlCenter.Api.Alexa;
using ControlCenter.Api.Endpoints;
using ControlCenter.Api.Ponte;
using ControlCenter.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ControlCenter.Api.Tests;

/// <summary>Faz o papel da Amazon: tem uma autoridade própria, publica o certificado e assina os pedidos.</summary>
public sealed class AmazonFalsa : HttpMessageHandler
{
    public const string Skill = "amzn1.ask.skill.teste";
    public const string Url = "https://s3.amazonaws.com/echo.api/echo-api-cert.pem";

    private readonly RSA _chave = RSA.Create(2048);
    private readonly string _pem;
    public X509Certificate2 Raiz { get; }
    public int Downloads;

    public AmazonFalsa(string nome = "echo-api.amazon.com", int venceEmDias = 30)
    {
        using var chaveRaiz = RSA.Create(2048);
        var pedidoRaiz = new CertificateRequest("CN=Raiz de teste", chaveRaiz, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        pedidoRaiz.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        var agora = DateTimeOffset.UtcNow;
        using var raiz = pedidoRaiz.CreateSelfSigned(agora.AddYears(-1), agora.AddYears(1));
        Raiz = X509CertificateLoader.LoadCertificate(raiz.RawData);

        var pedido = new CertificateRequest("CN=" + nome, _chave, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(nome);
        pedido.CertificateExtensions.Add(san.Build());
        using var folha = pedido.Create(raiz, agora.AddDays(-60), agora.AddDays(venceEmDias), [1, 2, 3, 4]);
        _pem = folha.ExportCertificatePem() + "\n" + Raiz.ExportCertificatePem();
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage pedido, CancellationToken ct)
    {
        Interlocked.Increment(ref Downloads);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_pem) });
    }

    public ApiFactory Api(IPonte? ponte = null, bool confiar = true) => new()
    {
        Ponte = ponte,
        Config = new() { ["Alexa:SkillId"] = Skill },
        Servicos = s =>
        {
            s.AddHttpClient(VerificadorAlexa.Cliente).ConfigurePrimaryHttpMessageHandler(() => this);
            if (confiar) s.AddSingleton(new RaizesAlexa([Raiz]));
        },
    };

    public static JsonObject Pedido(string? intent, params (string nome, string valor)[] slots)
    {
        var pedido = new JsonObject
        {
            ["type"] = intent == null ? "LaunchRequest" : "IntentRequest",
            ["requestId"] = Guid.NewGuid().ToString(),
            ["timestamp"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
        };
        if (intent != null)
        {
            var s = new JsonObject();
            foreach (var (nome, valor) in slots) s[nome] = new JsonObject { ["name"] = nome, ["value"] = valor };
            pedido["intent"] = new JsonObject { ["name"] = intent, ["slots"] = s };
        }
        return new JsonObject
        {
            ["version"] = "1.0",
            ["context"] = new JsonObject { ["System"] = new JsonObject { ["application"] = new JsonObject { ["applicationId"] = Skill } } },
            ["request"] = pedido,
        };
    }

    public HttpRequestMessage Assinar(JsonObject corpo, string url = Url)
    {
        var bytes = Encoding.UTF8.GetBytes(corpo.ToJsonString());
        var r = new HttpRequestMessage(HttpMethod.Post, "/alexa") { Content = new ByteArrayContent(bytes) };
        r.Content.Headers.ContentType = new("application/json");
        r.Headers.Add("SignatureCertChainUrl", url);
        r.Headers.Add("Signature-256", Convert.ToBase64String(_chave.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)));
        return r;
    }

    public async Task<string> FalarAsync(HttpClient c, string? intent, params (string, string)[] slots)
    {
        var r = await c.SendAsync(Assinar(Pedido(intent, slots)), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var json = await r.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return json.GetProperty("response").GetProperty("outputSpeech").GetProperty("text").GetString()!;
    }
}

public sealed class AlexaTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Anota os comandos e repassa à ponte simulada.</summary>
    private sealed class PonteEspia(TimeSpan demora = default) : IPonte
    {
        private readonly PonteSimulada _real = new();
        public readonly ConcurrentQueue<string> Comandos = new();

        public async Task<RespostaPonte> EnviarAsync(PedidoPonte p, CancellationToken ct)
        {
            Comandos.Enqueue($"{p.Comando} {p.Dados}".Trim());
            if (demora > TimeSpan.Zero) await Task.Delay(demora, ct);
            return await _real.EnviarAsync(p, ct);
        }
    }

    [Fact]
    public async Task Sem_skill_id_a_rota_nao_existe()
    {
        await using var api = new ApiFactory();
        var r = await api.CreateClient().PostAsync("/alexa", new StringContent("{}"), Ct);
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
    }

    [Fact]
    public async Task Pedido_assinado_funciona_e_o_certificado_e_baixado_uma_vez()
    {
        var amazon = new AmazonFalsa();
        await using var api = amazon.Api();
        var c = api.CreateClient();
        Assert.StartsWith("Control Center pronto", await amazon.FalarAsync(c, null));
        Assert.Equal("Luz acesa.", await amazon.FalarAsync(c, "LampadaIntent", ("acao", "acender")));
        Assert.Equal(1, amazon.Downloads);
    }

    [Theory]
    [InlineData("corpo")]
    [InlineData("sem-assinatura")]
    [InlineData("assinatura-torta")]
    [InlineData("url")]
    [InlineData("skill")]
    [InlineData("antigo")]
    [InlineData("futuro")]
    [InlineData("sem-horario")]
    public async Task Pedido_adulterado_e_recusado_sem_executar(string caso)
    {
        var amazon = new AmazonFalsa();
        var ponte = new PonteEspia();
        await using var api = amazon.Api(ponte);
        var corpo = AmazonFalsa.Pedido("LampadaIntent", ("acao", "acender"));
        var pedido = corpo["request"]!.AsObject();
        if (caso == "skill") corpo["context"]!["System"]!["application"]!["applicationId"] = "amzn1.ask.skill.outra";
        if (caso == "antigo") pedido["timestamp"] = DateTime.UtcNow.AddSeconds(-170).ToString("yyyy-MM-ddTHH:mm:ssZ");
        if (caso == "futuro") pedido["timestamp"] = DateTime.UtcNow.AddSeconds(170).ToString("yyyy-MM-ddTHH:mm:ssZ");
        if (caso == "sem-horario") pedido.Remove("timestamp");

        var r = amazon.Assinar(corpo, caso == "url" ? "https://exemplo.com/echo.api/cert.pem" : AmazonFalsa.Url);
        if (caso == "corpo") r.Content = new StringContent(corpo.ToJsonString().Replace("acender", "apagar"));
        if (caso is "sem-assinatura" or "assinatura-torta") r.Headers.Remove("Signature-256");
        if (caso == "assinatura-torta") r.Headers.Add("Signature-256", "isto nao e base64");

        Assert.Equal(HttpStatusCode.BadRequest, (await api.CreateClient().SendAsync(r, Ct)).StatusCode);
        Assert.Empty(ponte.Comandos);
        if (caso is "url" or "skill" or "antigo") Assert.Equal(0, amazon.Downloads);
    }

    [Theory]
    [InlineData("nome")]
    [InlineData("vencido")]
    [InlineData("raiz")]
    public async Task Certificado_ruim_e_recusado(string caso)
    {
        var amazon = caso switch
        {
            "nome" => new AmazonFalsa(nome: "exemplo.com"),
            "vencido" => new AmazonFalsa(venceEmDias: -1),
            _ => new AmazonFalsa(),
        };
        await using var api = amazon.Api(confiar: caso != "raiz");
        var r = await api.CreateClient().SendAsync(amazon.Assinar(AmazonFalsa.Pedido("TvLigarIntent")), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Theory]
    [InlineData("https://s3.amazonaws.com/echo.api/echo-api-cert.pem", true)]
    [InlineData("HTTPS://S3.amazonaws.com:443/echo.api/x/../echo-api-cert.pem", true)]
    [InlineData("http://s3.amazonaws.com/echo.api/cert.pem", false)]
    [InlineData("https://s3.amazonaws.com:563/echo.api/cert.pem", false)]
    [InlineData("https://s3.amazonaws.com/EcHo.aPi/cert.pem", false)]
    [InlineData("https://s3.amazonaws.com/echo.api/../meu-balde/cert.pem", false)]
    [InlineData("https://s3.amazonaws.com/echo.api/%2e%2e/meu-balde/cert.pem", false)]
    [InlineData("https://s3.amazonaws.com.exemplo.com/echo.api/cert.pem", false)]
    [InlineData("https://s3.amazonaws.com@exemplo.com/echo.api/cert.pem", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Endereco_do_certificado(string? url, bool valido) => Assert.Equal(valido, VerificadorAlexa.EnderecoValido(url) != null);

    [Fact]
    public async Task Pedido_repetido_ao_mesmo_tempo_executa_uma_vez()
    {
        var amazon = new AmazonFalsa();
        var ponte = new PonteEspia(TimeSpan.FromMilliseconds(200));
        await using var api = amazon.Api(ponte);
        var c = api.CreateClient();
        var corpo = AmazonFalsa.Pedido("TvVolumeIntent", ("acao", "aumentar"));
        var respostas = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => c.SendAsync(amazon.Assinar(corpo), Ct)));
        Assert.All(respostas, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Single(ponte.Comandos);
    }

    [Theory]
    [InlineData("LampadaIntent", "acao", "desligar", "\"ligada\":false")]
    [InlineData("LampadaIntent", "acao", "ligar", "\"ligada\":true")]
    [InlineData("TvHdmiIntent", "entrada", "computador", "\"pc\"")]
    [InlineData("TvHdmiIntent", "entrada", "Fire Stick", "\"outro\"")]
    [InlineData("TvVolumeIntent", "acao", "diminuir", "volume_menos")]
    [InlineData("ModoConsoleIntent", "launcher", "Xbox", "\"xbox\"")]
    [InlineData("AplicarCenaIntent", "cena", "filme", "\"Filme\"")]
    [InlineData("TrocarAudioIntent", "saida", "echo dot", "\"Echo Dot\"")]
    public async Task Frase_vira_o_comando_certo(string intent, string slot, string valor, string esperado)
    {
        var amazon = new AmazonFalsa();
        var ponte = new PonteEspia();
        await using var api = amazon.Api(ponte);
        await amazon.FalarAsync(api.CreateClient(), intent, (slot, valor));
        Assert.Contains(esperado, ponte.Comandos.Last());
    }

    [Theory]
    [InlineData("ER_SUCCESS_MATCH", "\"Echo Dot\"")]     // "caixinha" é sinônimo cadastrado
    [InlineData("ER_SUCCESS_NO_MATCH", null)]
    public async Task Sinonimo_vale_pelo_nome_cadastrado(string codigo, string? esperado)
    {
        var ponte = new PonteEspia();
        var intent = JsonSerializer.SerializeToElement(new
        {
            name = "TrocarAudioIntent",
            slots = new
            {
                saida = new
                {
                    value = "caixinha",
                    resolutions = new
                    {
                        resolutionsPerAuthority = new[] { new { status = new { code = codigo }, values = new[] { new { value = new { name = "Echo Dot" } } } } },
                    },
                },
            },
        });
        var fala = await new HabilidadeAlexa(ponte, Microsoft.Extensions.Logging.Abstractions.NullLogger<HabilidadeAlexa>.Instance).ResponderAsync(intent, Ct);
        Assert.Equal(esperado != null, fala.Sucesso);
        if (esperado != null) Assert.Contains(esperado, ponte.Comandos.Last());
    }

    [Theory]
    [InlineData("LampadaIntent")]
    [InlineData("TvHdmiIntent")]
    [InlineData("TvVolumeIntent")]
    [InlineData("ModoConsoleIntent")]
    [InlineData("AplicarCenaIntent")]
    public async Task Sem_entender_a_opcao_pergunta_em_vez_de_chutar(string intent)
    {
        var amazon = new AmazonFalsa();
        var ponte = new PonteEspia();
        await using var api = amazon.Api(ponte);
        Assert.EndsWith("?", await amazon.FalarAsync(api.CreateClient(), intent));
        Assert.Empty(ponte.Comandos);
    }

    [Fact]
    public async Task Falha_diz_o_motivo_real_e_entra_no_historico()
    {
        var amazon = new AmazonFalsa();
        await using var api = amazon.Api(new PonteComFalha(ErrosPonte.Indisponivel, "A TV não respondeu."));
        Assert.Equal("A TV não respondeu.", await amazon.FalarAsync(api.CreateClient(), "TvLigarIntent"));

        var c = await api.ClienteLogadoAsync();
        var historico = await c.GetStringAsync("/api/v1/historico", Ct);
        Assert.Contains("TvLigarIntent", historico);
        Assert.Contains("\"alexa\"", historico);
    }

    [Fact]
    public async Task Comando_demorado_responde_antes_de_a_Alexa_desistir()
    {
        var log = Microsoft.Extensions.Logging.Abstractions.NullLogger<HabilidadeAlexa>.Instance;
        var habilidade = new HabilidadeAlexa(new PonteEspia(TimeSpan.FromSeconds(30)), log) { Limite = TimeSpan.FromMilliseconds(100) };
        var fala = await habilidade.ResponderAsync(JsonSerializer.SerializeToElement(new { name = "ModoTvIntent" }), Ct);
        Assert.False(fala.Sucesso);
        Assert.Contains("demorando", fala.Texto);
    }

    [Fact]
    public async Task Todo_intent_do_modelo_de_voz_e_atendido()
    {
        var pasta = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(pasta!.FullName, "control-center.slnx"))) pasta = pasta.Parent;
        var modelo = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(pasta.FullName, "tools", "alexa", "modelo-pt-BR.json"), Ct));
        var idioma = modelo!["interactionModel"]!["languageModel"]!;
        var opcoes = idioma["types"]!.AsArray().ToDictionary(t => t!["name"]!.ToString(), t => t!["values"]!.AsArray()
            .SelectMany(v => new[] { v!["name"]!["value"]!.ToString() }.Concat(v["name"]!["synonyms"]?.AsArray().Select(x => x!.ToString()) ?? [])).ToList());

        var log = Microsoft.Extensions.Logging.Abstractions.NullLogger<HabilidadeAlexa>.Instance;
        foreach (var intent in idioma["intents"]!.AsArray())
        {
            string nome = intent!["name"]!.ToString();
            if (nome == "AMAZON.FallbackIntent") continue;
            var slot = intent["slots"]?.AsArray().FirstOrDefault();
            foreach (var valor in slot == null ? [""] : opcoes[slot["type"]!.ToString()])
            {
                var slots = slot == null ? [] : new Dictionary<string, object> { [slot["name"]!.ToString()] = new { value = valor } };
                var fala = await new HabilidadeAlexa(new PonteSimulada(), log)
                    .ResponderAsync(JsonSerializer.SerializeToElement(new { name = nome, slots }), Ct);
                Assert.False(fala.Texto.StartsWith("Não entendi") || fala.Texto.EndsWith('?'), $"{nome} \"{valor}\": {fala.Texto}");
            }
        }
    }
}
