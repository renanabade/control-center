using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinControl.Services;

namespace WinControl.Pages;

/// <summary>Quais blocos o painel mostra, e em que ordem.</summary>
public sealed partial class ConfigPainelPage : Page
{
    public ConfigPainelPage()
    {
        InitializeComponent();
        Montar();
    }

    private void Montar()
    {
        var ids = Acoes.Painel;
        Linhas.Children.Clear();
        for (int i = 0; i < ids.Count; i++)
        {
            int n = i;
            var a = Acoes.Buscar(ids[i]);
            string nome = a == null ? "Ação que não existe mais" : a.PodeUsar ? a.Curto ?? a.Nome : $"{a.Curto ?? a.Nome} ({(a.Aba == null ? "não encontrado" : "a configurar")})";
            var subir = Pecas.BotaoIcone("\uE70E", "Subir", () => Trocar(n, n - 1));
            var descer = Pecas.BotaoIcone("\uE70D", "Descer", () => Trocar(n, n + 1));
            subir.IsEnabled = i > 0;
            descer.IsEnabled = i < ids.Count - 1;
            Linhas.Children.Add(Pecas.Linha(
                (Pecas.Icone(a?.Icone ?? "\uE783"), "24"),
                (new TextBlock { Text = nome, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, "*"),
                (subir, "auto"), (descer, "auto"),
                (Pecas.BotaoIcone("\uE711", "Tirar do painel", () => Gravar(ids.Where((_, k) => k != n))), "auto")));
        }
        if (ids.Count == 0) Linhas.Children.Add(Pecas.Legenda("Nenhum bloco."));

        var novo = new SeletorAcao { Convite = "Adicionar um bloco", Filtro = a => !ids.Contains(a.Id) && a.Id != "painel" };
        novo.Mostrar(null);
        novo.Escolhida += id => Gravar(ids.Append(id));
        Adicionar.Content = novo;

        void Trocar(int de, int para) { if (Pecas.Mover(ids, de, para)) Gravar(ids); }
    }

    private void Gravar(IEnumerable<string> ids)
    {
        Acoes.GravarPainel(ids);
        Montar();
    }

    private void Ver_Click(object sender, RoutedEventArgs e) => App.OpenPanel().ShowNearTray();

    private void Restaurar_Click(object sender, RoutedEventArgs e) => Gravar(Conforto.DeFabrica("painel") is JsonArray a ? a.Select(x => x!.ToString()) : []);
}
