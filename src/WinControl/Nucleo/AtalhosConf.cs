using System.Text.Json.Nodes;

namespace WinControl.Services;

/// <summary>A lista de atalhos de teclado no conforto.json: [{"teclas": "Ctrl+Alt+R", "acao": "tela.girar"}].</summary>
public static class AtalhosConf
{
    public sealed record Item(string Teclas, string Acao);

    private static readonly (string chave, string acao)[] Antigas =
    [
        ("atalho_girar", "tela.girar"), ("atalho_tema", "tema"), ("atalho_tela", "tela.alternar"),
        ("atalho_painel", "painel"), ("atalho_audio", "audio.proxima"),
    ];

    /// <summary>
    /// Até a 1.1 havia uma chave por atalho. Troca pelas entradas da lista, sem perder o que foi escolhido nem religar o que
    /// foi desligado. Devolve se mudou algo. "dados" é o arquivo do usuário; o que não está nele vale o padrão.
    /// </summary>
    public static bool Migrar(JsonObject dados)
    {
        if (!Antigas.Any(a => dados.ContainsKey(a.chave))) return false;
        if (dados["atalhos"] is not JsonArray)
        {
            var lista = new JsonArray();
            foreach (var (chave, acao) in Antigas)
            {
                string teclas = dados.ContainsKey(chave) ? dados[chave]?.ToString() ?? ""
                    : chave switch { "atalho_girar" => "Ctrl+Alt+R", "atalho_tema" => "Win+Ctrl+Shift+D", _ => "" };
                if (Teclas.Ler(teclas) is { } t) lista.Add(new JsonObject { ["teclas"] = t.ToString(), ["acao"] = acao });
            }
            dados["atalhos"] = lista;
        }
        foreach (var (chave, _) in Antigas) dados.Remove(chave);
        return true;
    }

    public static List<Item> Ler(JsonNode? lista) =>
        (lista as JsonArray)?.OfType<JsonObject>()
            .Select(o => new Item(o["teclas"]?.ToString() ?? "", o["acao"]?.ToString() ?? ""))
            .Where(i => i.Acao.Length > 0).ToList() ?? [];

    public static JsonArray Gravar(IEnumerable<Item> itens) =>
        new(itens.Select(i => (JsonNode)new JsonObject { ["teclas"] = i.Teclas, ["acao"] = i.Acao }).ToArray());
}
