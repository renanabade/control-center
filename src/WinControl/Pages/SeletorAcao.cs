using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using WinControl.Services;

namespace WinControl.Pages;

/// <summary>O botão que mostra a ação escolhida e abre o catálogo inteiro, com busca, para trocar.</summary>
public sealed partial class SeletorAcao : Button
{
    private readonly TextBox _busca = new() { PlaceholderText = "Buscar: volume, cena, TV…" };
    private readonly ListView _lista = new() { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, MaxHeight = 340 };
    private readonly Flyout _flyout;
    private Acao? _primeira;

    public event Action<string>? Escolhida;

    /// <summary>O que aparece sem ação escolhida.</summary>
    public string Convite { get; init; } = "Escolher a ação";
    /// <summary>Oferece "Nenhuma", para desligar um gesto.</summary>
    public bool AceitaNenhuma { get; init; }
    public Func<Acao, bool>? Filtro { get; init; }

    public SeletorAcao()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Left;
        var caixa = new StackPanel { Width = 360, Spacing = 8 };
        caixa.Children.Add(_busca);
        caixa.Children.Add(_lista);
        _flyout = new Flyout { Content = caixa, Placement = FlyoutPlacementMode.Bottom };
        Flyout = _flyout;
        _flyout.Opening += (_, _) => { _busca.Text = ""; Listar(); };
        _busca.TextChanged += (_, _) => Listar();
        _busca.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || _primeira == null) return;
            e.Handled = true;
            Escolher(_primeira.Id);
        };
        _lista.ItemClick += (_, e) => { if ((e.ClickedItem as FrameworkElement)?.Tag is string id) Escolher(id); };
    }

    public void Mostrar(string? id)
    {
        var a = Acoes.Buscar(id);
        string texto = a?.Nome ?? (string.IsNullOrEmpty(id) ? Convite : "Ação que não existe mais");
        Content = Pecas.Linha((Pecas.Icone(a?.Icone ?? "\uE710", 14), "auto"), (new TextBlock { Text = texto, TextTrimming = TextTrimming.CharacterEllipsis }, "*"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, texto);
    }

    private void Escolher(string id)
    {
        _flyout.Hide();
        Mostrar(id);
        Escolhida?.Invoke(id);
    }

    private void Listar()
    {
        _lista.Items.Clear();
        _primeira = null;
        if (AceitaNenhuma && _busca.Text.Length == 0)
            _lista.Items.Add(new ListViewItem { Content = new TextBlock { Text = "Nenhuma", Tag = "" } });
        foreach (var grupo in Acoes.Todas().Where(a => Filtro?.Invoke(a) ?? true).Where(a => Busca.Combina($"{a.Nome} {a.Grupo}", _busca.Text)).GroupBy(a => a.Grupo))
        {
            _lista.Items.Add(new ListViewItem
            {
                IsHitTestVisible = false, IsTabStop = false, MinHeight = 32,
                Content = new TextBlock { Text = grupo.Key, Style = Pecas.Estilo("BodyStrongTextBlockStyle") },
            });
            foreach (var a in grupo)
            {
                _primeira ??= a;
                bool pode = a.PodeUsar;
                var linha = Pecas.Linha((Pecas.Icone(a.Icone, 14), "20"),
                    (new TextBlock { Text = pode ? a.Nome : $"{a.Nome} (a configurar)", TextTrimming = TextTrimming.CharacterEllipsis, Opacity = pode ? 1 : 0.6 }, "*"));
                linha.Tag = a.Id;
                var item = new ListViewItem { Content = linha, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, a.Nome);
                _lista.Items.Add(item);
            }
        }
        if (_primeira == null) _lista.Items.Add(new ListViewItem { IsHitTestVisible = false, Content = Pecas.Legenda("Nada com esse nome.") });
    }
}
