using System.Net;
using System.Net.Sockets;
using ControlCenter.Api.Ponte;
using ControlCenter.Contracts;
using Microsoft.Extensions.Options;

namespace ControlCenter.Api.Casa;

/// <summary>A TV Roku pela rede local (ECP, porta 8060).</summary>
public sealed class TvCasa(IHttpClientFactory http, IOptions<OpcoesCasa> opcoes, ILogger<TvCasa> log)
{
    public const string Cliente = "roku";
    // cabe nos 8 s que a Alexa espera
    private static readonly TimeSpan LimiteAcordar = TimeSpan.FromSeconds(5.5), EntreTentativas = TimeSpan.FromSeconds(0.7);

    public async Task ExecutarAsync(string acao, CancellationToken ct)
    {
        var o = opcoes.Value;
        if (string.IsNullOrWhiteSpace(o.RokuIp)) throw new PonteException(ErrosPonte.Indisponivel, "A TV não está configurada no servidor.");
        string caminho = acao switch
        {
            "ligar" => "keypress/PowerOn",
            "desligar" => "keypress/PowerOff",
            "pc" => $"launch/{o.HdmiPc}",
            "outro" => $"launch/{o.HdmiOutro}",
            "volume_mais" => "keypress/VolumeUp",
            "volume_menos" => "keypress/VolumeDown",
            "mudo" => "keypress/VolumeMute",
            _ => throw new PonteException(ErrosPonte.Invalido, $"Ação desconhecida para a TV: {acao}."),
        };
        if (acao == "ligar" && LerMac(o.RokuMac) is { } mac)
        {
            await AcordarAsync(o.RokuIp, caminho, mac, ct);
            return;
        }
        await PedirAsync(o.RokuIp, caminho, ct);
    }

    /// <summary>Desligada há um tempo, a TV sai da rede: o pacote a acorda, e o comando insiste até ela voltar.</summary>
    private async Task AcordarAsync(string ip, string caminho, byte[] mac, CancellationToken ct)
    {
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limite.CancelAfter(LimiteAcordar);
        while (true)
        {
            EnviarWol(mac);
            try
            {
                await PedirAsync(ip, caminho, limite.Token);
                return;
            }
            catch (PonteException) when (!limite.IsCancellationRequested) { /* ainda acordando */ }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw SemResposta(); }
            try { await Task.Delay(EntreTentativas, limite.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw SemResposta(); }
        }
    }

    private static PonteException SemResposta() => new(ErrosPonte.Indisponivel, "A TV não respondeu.");

    internal static byte[]? LerMac(string mac)
    {
        string hex = mac.Replace(":", "").Replace("-", "").Trim();
        return hex.Length == 12 && hex.All(char.IsAsciiHexDigit) ? Convert.FromHexString(hex) : null;
    }

    /// <summary>Seis bytes FF e o MAC dezesseis vezes.</summary>
    internal static byte[] PacoteWol(byte[] mac) =>
        [.. Enumerable.Repeat((byte)0xFF, 6), .. Enumerable.Repeat(mac, 16).SelectMany(b => b)];

    private void EnviarWol(byte[] mac)
    {
        try
        {
            using var udp = new UdpClient { EnableBroadcast = true };
            udp.Send(PacoteWol(mac), new IPEndPoint(IPAddress.Broadcast, 9));
        }
        catch (SocketException e) { log.LogWarning("Não consegui enviar o Wake-on-LAN: {Erro}", e.Message); }
    }

    private async Task PedirAsync(string ip, string caminho, CancellationToken ct)
    {
        try
        {
            using var r = await http.CreateClient(Cliente).PostAsync($"http://{ip}:8060/{caminho}", null, ct);
            if (r.IsSuccessStatusCode) return;
            log.LogWarning("A TV respondeu {Status} a {Caminho}", (int)r.StatusCode, caminho);
            throw new PonteException(ErrosPonte.Indisponivel, "A TV recusou o comando.");
        }
        catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            log.LogWarning("A TV não respondeu a {Caminho}: {Erro}", caminho, e.Message);
            throw SemResposta();
        }
    }
}
