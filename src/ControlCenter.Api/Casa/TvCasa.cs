using ControlCenter.Api.Ponte;
using ControlCenter.Contracts;
using Microsoft.Extensions.Options;

namespace ControlCenter.Api.Casa;

/// <summary>A TV Roku pela rede local (ECP, porta 8060).</summary>
public sealed class TvCasa(IHttpClientFactory http, IOptions<OpcoesCasa> opcoes, ILogger<TvCasa> log)
{
    public const string Cliente = "roku";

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
        try
        {
            using var r = await http.CreateClient(Cliente).PostAsync($"http://{o.RokuIp}:8060/{caminho}", null, ct);
            if (r.IsSuccessStatusCode) return;
            log.LogWarning("A TV respondeu {Status} a {Caminho}", (int)r.StatusCode, caminho);
            throw new PonteException(ErrosPonte.Indisponivel, "A TV recusou o comando.");
        }
        catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            log.LogWarning("A TV não respondeu a {Caminho}: {Erro}", caminho, e.Message);
            throw new PonteException(ErrosPonte.Indisponivel, "A TV não respondeu.");
        }
    }
}
