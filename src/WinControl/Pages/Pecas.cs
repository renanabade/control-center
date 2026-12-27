using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinControl.Pages;

/// <summary>Pedaços de tela que se repetem nas páginas montadas pelo código.</summary>
internal static class Pecas
{
    public static Style Estilo(string nome) => (Style)Application.Current.Resources[nome];

    // opacidade em vez de um pincel do tema: acompanha a troca de claro para escuro e o fundo de destaque do bloco ligado
    public static TextBlock Legenda(string texto, bool fraca = true) => new()
    {
        Text = texto,
        TextWrapping = TextWrapping.Wrap,
        Opacity = fraca ? 0.72 : 1,
        Style = Estilo("CaptionTextBlockStyle"),
    };

    public static FontIcon Icone(string glifo, double tamanho = 16) => new() { Glyph = glifo, FontSize = tamanho, VerticalAlignment = VerticalAlignment.Center };

    public static Button BotaoIcone(string glifo, string dica, Action clique)
    {
        var b = new Button { Content = Icone(glifo, 14), Style = Estilo("SubtleButtonStyle"), Padding = new Thickness(8), VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(b, dica);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, dica);
        b.Click += (_, _) => clique();
        return b;
    }

    /// <summary>Uma linha: as larguras são "*", "2*", "auto" ou um número.</summary>
    public static Grid Linha(params (FrameworkElement peca, string largura)[] partes)
    {
        var g = new Grid { ColumnSpacing = 8 };
        foreach (var (peca, largura) in partes)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = largura == "auto" ? GridLength.Auto
                    : largura.EndsWith('*') ? new GridLength(largura.Length == 1 ? 1 : int.Parse(largura[..^1]), GridUnitType.Star)
                    : new GridLength(int.Parse(largura)),
            });
            Grid.SetColumn(peca, g.ColumnDefinitions.Count - 1);
            g.Children.Add(peca);
        }
        return g;
    }

    public static bool Mover<T>(List<T> lista, int de, int para)
    {
        if (para < 0 || para >= lista.Count) return false;
        (lista[de], lista[para]) = (lista[para], lista[de]);
        return true;
    }
}
