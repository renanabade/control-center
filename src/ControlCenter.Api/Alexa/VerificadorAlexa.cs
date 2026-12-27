using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ControlCenter.Api.Alexa;

/// <summary>Raízes em que confiar. Null: as do sistema. Existe para os testes terem a própria.</summary>
public sealed record RaizesAlexa(X509Certificate2Collection? Certificados);

/// <summary>
/// Confere que o pedido saiu mesmo da Amazon, como ela exige de quem hospeda a própria skill:
/// https://developer.amazon.com/en-US/docs/alexa/custom-skills/host-a-custom-skill-as-a-web-service.html
/// </summary>
public sealed class VerificadorAlexa(IHttpClientFactory http, RaizesAlexa raizes, TimeProvider relogio, ILogger<VerificadorAlexa> log)
{
    public const string Cliente = "alexa-certificado";
    private const string NomeEsperado = "echo-api.amazon.com";

    private readonly ConcurrentDictionary<string, X509Certificate2> _conferidos = new();

    public async Task<bool> ConferirAsync(string? urlCertificado, string? assinatura, byte[] corpo, CancellationToken ct)
    {
        if (EnderecoValido(urlCertificado) is not { } endereco || string.IsNullOrEmpty(assinatura)) return false;
        try
        {
            var bytes = Convert.FromBase64String(assinatura);
            var certificado = await ObterAsync(endereco, ct);
            using var chave = certificado?.GetRSAPublicKey();
            return chave != null && chave.VerifyData(corpo, bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or HttpRequestException
                                  || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            log.LogWarning("Alexa: não consegui conferir a assinatura: {Erro}", e.Message);
            return false;
        }
    }

    /// <summary>Só o endereço onde a Amazon publica os certificados. Sem isso, qualquer um assinaria com um certificado próprio.</summary>
    internal static Uri? EnderecoValido(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u)     // já resolve os "../" do caminho
        && u.Scheme == Uri.UriSchemeHttps
        && u.Host.Equals("s3.amazonaws.com", StringComparison.OrdinalIgnoreCase)
        && u.Port == 443
        && u.UserInfo.Length == 0
        && u.AbsolutePath.StartsWith("/echo.api/", StringComparison.Ordinal)
        && !u.AbsolutePath.Contains('%')
            ? u : null;

    private async Task<X509Certificate2?> ObterAsync(Uri endereco, CancellationToken ct)
    {
        string chave = endereco.GetLeftPart(UriPartial.Path);
        var agora = relogio.GetUtcNow().UtcDateTime;
        if (_conferidos.TryGetValue(chave, out var guardado))
        {
            if (Vigente(guardado, agora)) return guardado;
            _conferidos.TryRemove(chave, out _);
        }

        var cadeia = new X509Certificate2Collection();
        cadeia.ImportFromPem(await http.CreateClient(Cliente).GetStringAsync(chave, ct));
        if (cadeia.Count == 0 || !Confiavel(cadeia, agora)) return null;
        return _conferidos[chave] = cadeia[0];     // só entra o que passou: endereço inventado não enche a memória
    }

    private static bool Vigente(X509Certificate2 c, DateTime agora) =>
        agora >= c.NotBefore.ToUniversalTime() && agora <= c.NotAfter.ToUniversalTime();

    private bool Confiavel(X509Certificate2Collection certificados, DateTime agora)
    {
        var folha = certificados[0];
        if (!Vigente(folha, agora) || !folha.MatchesHostname(NomeEsperado, allowWildcards: false, allowCommonName: false))
        {
            log.LogWarning("Alexa: certificado vencido ou que não é de {Nome}", NomeEsperado);
            return false;
        }
        using var cadeia = new X509Chain();
        cadeia.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        cadeia.ChainPolicy.VerificationTime = agora;
        cadeia.ChainPolicy.ExtraStore.AddRange(certificados);
        if (raizes.Certificados is { } proprias)
        {
            cadeia.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            cadeia.ChainPolicy.CustomTrustStore.AddRange(proprias);
        }
        if (cadeia.Build(folha)) return true;
        log.LogWarning("Alexa: cadeia do certificado recusada: {Motivo}", string.Join("; ", cadeia.ChainStatus.Select(s => s.Status)));
        return false;
    }
}
