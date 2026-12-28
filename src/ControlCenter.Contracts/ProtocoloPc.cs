using System.Net.WebSockets;
using System.Text.Json;

namespace ControlCenter.Contracts;

/// <summary>Uma mensagem entre o servidor e o PC. O id junta a resposta ao pedido, porque vários podem andar ao mesmo tempo.</summary>
public sealed record MensagemPc(string Id, PedidoPonte? Pedido = null, RespostaPonte? Resposta = null);

/// <summary>
/// A conexão que o PC abre com o servidor e deixa aberta: cada mensagem de texto do WebSocket é um <see cref="MensagemPc"/>.
/// É o PC que conecta, então ele não precisa de porta aberta nem de endereço fixo.
/// </summary>
public static class ProtocoloPc
{
    public const string Caminho = "/api/v1/pc/conexao";
    public const string CabecalhoChave = "X-Chave-Pc";
    /// <summary>A chave é gerada, não inventada: curta, daria para adivinhar.</summary>
    public const int ChaveMinima = 32;
    private const int TamanhoMaximo = 1024 * 1024;

    /// <summary>Quem chama garante um envio por vez. Cancelar um envio pela metade derruba a conexão: é regra do WebSocket.</summary>
    public static Task EnviarAsync(WebSocket ws, MensagemPc mensagem, CancellationToken ct) =>
        ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(mensagem, ProtocoloPonte.Json), WebSocketMessageType.Text, true, ct);

    /// <summary>Null quando o outro lado encerrou a conexão.</summary>
    public static async Task<MensagemPc?> ReceberAsync(WebSocket ws, CancellationToken ct)
    {
        var parte = new byte[4096];
        using var corpo = new MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(parte, ct);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            if (r.MessageType != WebSocketMessageType.Text) throw new InvalidDataException("mensagem que não é texto");
            if (corpo.Length + r.Count > TamanhoMaximo) throw new InvalidDataException("mensagem grande demais");
            corpo.Write(parte, 0, r.Count);
            if (!r.EndOfMessage) continue;
            try
            {
                var m = JsonSerializer.Deserialize<MensagemPc>(corpo.GetBuffer().AsSpan(0, (int)corpo.Length), ProtocoloPonte.Json);
                return m is { Id.Length: > 0 } ? m : throw new InvalidDataException("mensagem sem id");
            }
            catch (JsonException e) { throw new InvalidDataException("mensagem que não é JSON", e); }
        }
    }
}
