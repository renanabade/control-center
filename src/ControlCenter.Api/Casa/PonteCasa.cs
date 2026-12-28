using System.Text.Json;
using ControlCenter.Api.Ponte;
using ControlCenter.Contracts;
using Microsoft.Extensions.Options;

namespace ControlCenter.Api.Casa;

public sealed class OpcoesCasa
{
    public const string Secao = "Casa";

    /// <summary>
    /// Fala com as lâmpadas direto daqui, sem o PC. Desligado no serviço do Windows, onde o app já faz isso e sabe do
    /// ajuste que uma cena deixou combinado.
    /// </summary>
    public bool Lampadas { get; set; }

    /// <summary>No mesmo formato do lamp_config.json do app. Vazio: lamp_config.json na pasta de dados.</summary>
    public string ArquivoLampadas { get; set; } = "";

    public string RokuIp { get; set; } = "";
    /// <summary>Opcional: acorda a TV que desliga a rede junto (Wake-on-LAN). Num container, só funciona com a rede do host.</summary>
    public string RokuMac { get; set; } = "";
    public string HdmiPc { get; set; } = "tvinput.hdmi2";
    public string HdmiOutro { get; set; } = "tvinput.hdmi1";
}

/// <summary>Atende aqui o que é da casa e passa adiante o que é do PC.</summary>
public sealed class PonteCasa(IPonte pc, LampadasCasa lampadas, TvCasa tv, IOptions<OpcoesCasa> opcoes) : IPonte
{
    public async Task<RespostaPonte> EnviarAsync(PedidoPonte pedido, CancellationToken ct)
    {
        try
        {
            if (pedido.Comando == ComandosPonte.TvCasa)
            {
                await tv.ExecutarAsync(Args<ComandoTvCasa>(pedido).Acao ?? "", ct);
                return Ok(true);
            }
            if (!opcoes.Value.Lampadas) return await pc.EnviarAsync(pedido, ct);
            return pedido.Comando switch
            {
                ComandosPonte.LampadaEstado => Ok(await lampadas.EstadoAsync(ct)),
                ComandosPonte.LampadaEnergia => Ok(await lampadas.EnergiaAsync(Args<AjusteEnergia>(pedido).Ligada!.Value, ct)),
                ComandosPonte.LampadaAjustar => Ok(await lampadas.AjustarAsync(Args<AjusteLampada>(pedido), ct)),
                ComandosPonte.LampadaTimer => Ok(await lampadas.TimerAsync(Args<AjusteTimer>(pedido).Minutos!.Value, ct)),
                _ => await pc.EnviarAsync(pedido, ct),
            };
        }
        catch (PonteException e)
        {
            return new RespostaPonte(false, Erro: e.Codigo, Mensagem: e.Message);
        }
    }

    private static T Args<T>(PedidoPonte p) => p.Dados!.Value.Deserialize<T>(ProtocoloPonte.Json)!;

    private static RespostaPonte Ok(object dados) => new(true, JsonSerializer.SerializeToElement(dados, ProtocoloPonte.Json));
}

/// <summary>Servidor sem PC conectado: falha na hora, com o motivo certo.</summary>
public sealed class PonteNenhuma : IPonte
{
    public Task<RespostaPonte> EnviarAsync(PedidoPonte pedido, CancellationToken ct) =>
        Task.FromResult(new RespostaPonte(false, Erro: ErrosPonte.Indisponivel, Mensagem: "O PC não está conectado ao servidor."));
}
