using System.Collections.Concurrent;
using System.Threading.Channels;

namespace ControlCenter.Api.Infra;

public sealed record EventoApi(string Tipo, string Acao, string Alvo, DateTime QuandoUtc, object? Dados);

/// <summary>
/// Barramento pub/sub em memória para distribuir eventos de comandos concluídos
/// tanto para clientes SSE (GET /api/v1/eventos) quanto para o despachante de Webhooks.
/// </summary>
public sealed class BarramentoEventos
{
    private readonly ConcurrentDictionary<Guid, Channel<EventoApi>> _assinantes = new();

    public (Guid Id, ChannelReader<EventoApi> Reader) Inscrever(int capacidade = 64)
    {
        var id = Guid.NewGuid();
        var canal = Channel.CreateBounded<EventoApi>(new BoundedChannelOptions(capacidade)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        _assinantes[id] = canal;
        return (id, canal.Reader);
    }

    public void Cancelar(Guid id)
    {
        if (_assinantes.TryRemove(id, out var canal))
            canal.Writer.TryComplete();
    }

    public void Publicar(EventoApi evento)
    {
        foreach (var (_, canal) in _assinantes)
            canal.Writer.TryWrite(evento);
    }
}
