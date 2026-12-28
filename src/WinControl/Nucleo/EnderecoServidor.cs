namespace WinControl.Services;

/// <summary>O que a pessoa digita vira o endereço da conexão, e quanto esperar entre as tentativas.</summary>
public static class EnderecoServidor
{
    /// <summary>
    /// Aceita só o nome ("server.exemplo.com") ou o endereço completo. Sem criptografia, só neste próprio PC: a chave
    /// passaria aberta pela rede.
    /// </summary>
    public static (Uri? uri, string? erro) Ler(string texto, string caminho)
    {
        texto = texto.Trim().TrimEnd('/');
        if (texto.Length == 0) return (null, "Digite o endereço do servidor.");
        if (!texto.Contains("://")) texto = "https://" + texto;
        if (!Uri.TryCreate(texto, UriKind.Absolute, out var u) || u.Host.Length == 0) return (null, "Endereço inválido.");
        bool seguro = u.Scheme is "https" or "wss";
        if (!seguro && u.Scheme is not ("http" or "ws")) return (null, "O endereço precisa começar com https://.");
        if (!seguro && !u.IsLoopback) return (null, "Use https://: sem ele, a chave passaria aberta pela rede.");
        return (new UriBuilder(seguro ? "wss" : "ws", u.Host, u.Port, caminho).Uri, null);
    }

    /// <summary>Dobra a cada falha, até um minuto: volta rápido de uma queda curta sem insistir num servidor desligado.</summary>
    public static TimeSpan Espera(int falhas) => TimeSpan.FromSeconds(Math.Min(60, 2 << Math.Clamp(falhas, 0, 5)));
}
