using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using ControlCenter.Api.Dados;
using ControlCenter.Api.Ponte;
using ControlCenter.Contracts;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace ControlCenter.Api.Infra;

/// <summary>
/// Garante idempotência usando o header Idempotency-Key persistido no próprio SQLite (sem Redis).
/// Ideal para retries de clientes HTTP e do adapter da Alexa (enviando o requestId).
/// </summary>
public sealed class FiltroIdempotencia(HistoricoDb db, TimeProvider relogio, ILogger<FiltroIdempotencia> log) : IEndpointFilter
{
    private static readonly TimeSpan Validade = TimeSpan.FromHours(24);
    private const int MaxChave = 128, MaxCorpo = 16000;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        var chave = http.Request.Headers["Idempotency-Key"].FirstOrDefault()?.Trim();
        if (string.IsNullOrEmpty(chave)) return await next(ctx);
        if (chave.Length > MaxChave)
            return Results.Problem("Header Idempotency-Key excede 128 caracteres.", statusCode: StatusCodes.Status400BadRequest);

        var usuario = http.User.FindFirstValue("sub") ?? "?";
        var metodo = http.Request.Method;
        var caminho = http.Request.Path.Value ?? "";
        var limite = relogio.GetUtcNow().UtcDateTime - Validade;

        var existente = await db.Idempotencias.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Chave == chave && x.Usuario == usuario && x.Metodo == metodo && x.Caminho == caminho,
                http.RequestAborted);
        if (existente != null && existente.CriadoUtc >= limite)
        {
            http.Response.Headers["Idempotency-Replayed"] = "true";
            return Results.Content(existente.CorpoJson, "application/json", statusCode: existente.Status);
        }

        var resultado = await next(ctx);
        int status = (resultado as IStatusCodeHttpResult)?.StatusCode ?? StatusCodes.Status200OK;
        if (status < 500)
        {
            try
            {
                if (existente != null)
                {
                    db.Idempotencias.Remove(existente);
                    await db.SaveChangesAsync(CancellationToken.None);
                }

                string corpo = resultado switch
                {
                    IValueHttpResult { Value: { } val } => JsonSerializer.Serialize(val, val.GetType(), ProtocoloPonte.Json),
                    IResult => "{}",
                    null => "{}",
                    _ => JsonSerializer.Serialize(resultado, resultado.GetType(), ProtocoloPonte.Json),
                };
                if (corpo.Length <= MaxCorpo)
                {
                    db.Idempotencias.Add(new RegistroIdempotencia
                    {
                        Chave = chave,
                        Usuario = usuario,
                        Metodo = metodo,
                        Caminho = caminho,
                        Status = status,
                        CorpoJson = corpo,
                        CriadoUtc = relogio.GetUtcNow().UtcDateTime,
                    });
                    await db.SaveChangesAsync(CancellationToken.None);
                }
            }
            catch (DbUpdateException e) { log.LogWarning(e, "Corrida ao gravar Idempotency-Key {Chave}", chave); }
            catch (Exception e) { log.LogError(e, "Erro ao gravar Idempotency-Key {Chave}", chave); }
        }
        return resultado;
    }
}

/// <summary>Roda o validador do FluentValidation do corpo do pedido e devolve 400 no formato ValidationProblemDetails.</summary>
public sealed class FiltroValidacao<T>(IValidator<T> validador) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var corpo = ctx.Arguments.OfType<T>().FirstOrDefault();
        if (corpo == null) return Results.Problem("Corpo do pedido ausente.", statusCode: StatusCodes.Status400BadRequest);
        var r = await validador.ValidateAsync(corpo, ctx.HttpContext.RequestAborted);
        return r.IsValid ? await next(ctx) : Results.ValidationProblem(r.ToDictionary());
    }
}

/// <summary>Grava no histórico todo comando que chegou aos aparelhos, inclusive os que falharam.</summary>
public sealed class FiltroHistorico(
    HistoricoDb db,
    TimeProvider relogio,
    BarramentoEventos barramento,
    ILogger<FiltroHistorico> log) : IEndpointFilter
{
    private const int MaxDados = 2000, MaxErro = 500;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var inicio = Stopwatch.GetTimestamp();
        try
        {
            var resultado = await next(ctx);
            int status = (resultado as IStatusCodeHttpResult)?.StatusCode ?? StatusCodes.Status200OK;
            await Gravar(ctx, inicio, status, null);
            if (status < 400)
            {
                var http = ctx.HttpContext;
                var acao = http.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? "?";
                var alvo = http.Request.Path.Value ?? "";
                var valor = resultado is IValueHttpResult vr ? vr.Value : (resultado is IResult ? null : resultado);
                barramento.Publicar(new EventoApi("comando", acao, alvo, relogio.GetUtcNow().UtcDateTime, valor));
            }
            return resultado;
        }
        catch (PonteException e)
        {
            await Gravar(ctx, inicio, e.StatusHttp, e.Message);
            throw;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await Gravar(ctx, inicio, StatusCodes.Status500InternalServerError, "Erro interno.");
            throw;
        }
    }

    private async Task Gravar(EndpointFilterInvocationContext ctx, long inicio, int status, string? erro)
    {
        var http = ctx.HttpContext;
        try
        {
            db.Comandos.Add(new RegistroComando
            {
                QuandoUtc = relogio.GetUtcNow().UtcDateTime,
                Usuario = http.User.FindFirstValue("sub") ?? "?",
                Acao = http.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? "?",
                Alvo = Cortar(http.Request.Path.Value ?? "", 300)!,
                Dados = Cortar(Corpo(ctx), MaxDados),
                Status = status,
                Sucesso = status < 400,
                Erro = Cortar(erro, MaxErro),
                DuracaoMs = (long)Stopwatch.GetElapsedTime(inicio).TotalMilliseconds,
            });
            // sem o token do pedido: o comando já foi executado, mesmo que o cliente tenha desistido de esperar
            await db.SaveChangesAsync(CancellationToken.None);
        }
        // uma falha no histórico não pode transformar um comando que funcionou em erro para o cliente
        catch (Exception e) { log.LogError(e, "Não consegui gravar o comando no histórico"); }
    }

    /// <summary>Só os tipos do contrato entram no histórico: o resto dos argumentos são serviços injetados.</summary>
    private static string? Corpo(EndpointFilterInvocationContext ctx)
    {
        var corpo = ctx.Arguments.FirstOrDefault(a => a?.GetType().Assembly == typeof(AjusteLampada).Assembly);
        return corpo == null ? null : JsonSerializer.Serialize(corpo, corpo.GetType(), ProtocoloPonte.Json);
    }

    private static string? Cortar(string? s, int max) => s == null || s.Length <= max ? s : s[..max];
}
