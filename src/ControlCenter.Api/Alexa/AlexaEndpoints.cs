using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControlCenter.Api.Dados;
using ControlCenter.Api.Infra;
using Microsoft.Extensions.Caching.Memory;

namespace ControlCenter.Api.Alexa;

public sealed class OpcoesAlexa
{
    public const string Secao = "Alexa";

    /// <summary>O id da skill (amzn1.ask.skill...). Sem ele, o endpoint nem existe.</summary>
    public string SkillId { get; set; } = "";
}

public static class AlexaEndpoints
{
    private const int CorpoMaximo = 128 * 1024;
    private static readonly TimeSpan Tolerancia = TimeSpan.FromSeconds(150);     // o máximo que a Amazon aceita

    /// <summary>
    /// É a única rota feita para ficar na internet. Não usa o JWT: quem prova a origem é a assinatura da Amazon, e quem
    /// prova que é a sua skill é o id.
    /// </summary>
    public static void MapAlexa(this WebApplication app)
    {
        string skill = app.Configuration.GetSection(OpcoesAlexa.Secao).Get<OpcoesAlexa>()?.SkillId.Trim() ?? "";
        if (skill.Length == 0) return;
        // o Delegate faz a resposta ser escrita: só com HttpContext, o ASP.NET a descartaria
        app.MapPost("/alexa", (Delegate)((HttpContext http) => AtenderAsync(http, skill))).AllowAnonymous().ExcludeFromDescription();
    }

    private static async Task<IResult> AtenderAsync(HttpContext http, string skill)
    {
        var ct = http.RequestAborted;
        var servicos = http.RequestServices;
        var agora = servicos.GetRequiredService<TimeProvider>().GetUtcNow();
        var log = servicos.GetRequiredService<ILoggerFactory>().CreateLogger("ControlCenter.Api.Alexa");

        if (await LerCorpoAsync(http.Request, ct) is not { } corpo) return Recusar(log, "corpo grande demais");
        JsonElement raiz;
        try
        {
            using var doc = JsonDocument.Parse(corpo);
            raiz = doc.RootElement.Clone();
        }
        catch (JsonException) { return Recusar(log, "corpo que não é JSON"); }

        // primeiro o que é barato: o certificado só é baixado para quem já acertou o id e a hora
        if (IdDaSkill(raiz) != skill) return Recusar(log, "id de outra skill");
        if (Campo(raiz, "request") is not { } pedido
            || !DateTimeOffset.TryParse(Texto(pedido, "timestamp"), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var enviado)
            || (agora - enviado).Duration() > Tolerancia) return Recusar(log, "horário fora da tolerância");
        if (!await servicos.GetRequiredService<VerificadorAlexa>().ConferirAsync(
                http.Request.Headers["SignatureCertChainUrl"], http.Request.Headers["Signature-256"], corpo, ct))
            return Recusar(log, "assinatura inválida");

        switch (Texto(pedido, "type"))
        {
            case "LaunchRequest": return Responder(HabilidadeAlexa.Abertura());
            case "IntentRequest" when Campo(pedido, "intent") is { } intent:
                // um pedido repetido, pela Amazon ou por quem o capturou, recebe a mesma resposta sem executar de novo
                var cache = servicos.GetRequiredService<IMemoryCache>();
                var escopos = servicos.GetRequiredService<IServiceScopeFactory>();
                Lazy<Task<Fala>> execucao;
                lock (cache)     // GetOrCreate sozinho deixaria dois pedidos iguais ao mesmo tempo executarem
                {
                    execucao = cache.GetOrCreate("alexa:" + Texto(pedido, "requestId"), e =>
                    {
                        e.AbsoluteExpirationRelativeToNow = Tolerancia * 3;
                        return new Lazy<Task<Fala>>(() => ExecutarAsync(escopos, intent, log));
                    })!;
                }
                return Responder(await execucao.Value.WaitAsync(ct));
            default: return Responder(null);     // SessionEndedRequest não aceita fala
        }
    }

    /// <summary>Com escopo próprio e sem o token do pedido: quem repetir o pedido espera esta mesma execução.</summary>
    private static async Task<Fala> ExecutarAsync(IServiceScopeFactory escopos, JsonElement intent, ILogger log)
    {
        await using var escopo = escopos.CreateAsyncScope();
        var servicos = escopo.ServiceProvider;
        var inicio = Stopwatch.GetTimestamp();
        Fala fala;
        try { fala = await servicos.GetRequiredService<HabilidadeAlexa>().ResponderAsync(intent, CancellationToken.None); }
        catch (Exception e)
        {
            log.LogError(e, "Alexa: erro ao executar o intent");
            fala = new Fala("Deu um erro ao executar o comando.", Sucesso: false);
        }

        string nome = Texto(intent, "name");
        var quando = servicos.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        if (fala.Sucesso)
            servicos.GetRequiredService<BarramentoEventos>().Publicar(new EventoApi("comando", nome, "/alexa", quando, null));
        try
        {
            var db = servicos.GetRequiredService<HistoricoDb>();
            db.Comandos.Add(new RegistroComando
            {
                QuandoUtc = quando,
                Usuario = "alexa",
                Acao = nome.Length <= 100 ? nome : nome[..100],
                Alvo = "/alexa",
                Status = fala.Sucesso ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable,
                Sucesso = fala.Sucesso,
                Erro = fala.Sucesso ? null : fala.Texto,
                DuracaoMs = (long)Stopwatch.GetElapsedTime(inicio).TotalMilliseconds,
            });
            await db.SaveChangesAsync();
        }
        // o comando já foi executado: o histórico não pode transformá-lo em erro
        catch (Exception e) { log.LogError(e, "Não consegui gravar o comando da Alexa no histórico"); }
        return fala;
    }

    private static async Task<byte[]?> LerCorpoAsync(HttpRequest pedido, CancellationToken ct)
    {
        using var destino = new MemoryStream();
        var parte = new byte[8192];
        int lidos;
        while ((lidos = await pedido.Body.ReadAsync(parte, ct)) > 0)
        {
            if (destino.Length + lidos > CorpoMaximo) return null;
            destino.Write(parte, 0, lidos);
        }
        return destino.ToArray();
    }

    /// <summary>O motivo só vai para o log: quem está tentando não precisa saber o que faltou.</summary>
    private static IResult Recusar(ILogger log, string motivo)
    {
        log.LogWarning("Alexa: pedido recusado: {Motivo}", motivo);
        return Results.BadRequest();
    }

    private static IResult Responder(Fala? fala)
    {
        var resposta = new JsonObject();
        if (fala != null)
        {
            resposta["outputSpeech"] = new JsonObject { ["type"] = "PlainText", ["text"] = fala.Texto };
            resposta["shouldEndSession"] = fala.Encerrar;
        }
        return Results.Json(new JsonObject { ["version"] = "1.0", ["response"] = resposta });
    }

    private static string IdDaSkill(JsonElement raiz)
    {
        var app = Campo(raiz, "context") is { } c && Campo(c, "System") is { } s ? Campo(s, "application") : null;
        app ??= Campo(raiz, "session") is { } sessao ? Campo(sessao, "application") : null;
        return app is { } a ? Texto(a, "applicationId") : "";
    }

    private static JsonElement? Campo(JsonElement e, string nome) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    private static string Texto(JsonElement e, string nome) =>
        e.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
}
