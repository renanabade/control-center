using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using WinControl.Services;

namespace WinControl.Pages;

/// <summary>Controle remoto da TV: teclas, entradas, aplicativos e os modos que juntam TV e PC.</summary>
public sealed partial class TvPage : Page
{
    // uma tecla de cada vez, na ordem em que foram apertadas. Static: a página é recriada, e a fila da anterior pode não ter acabado
    private static Task _fila = Task.CompletedTask;
    private static int _naFila;
    private const int MaximoNaFila = 6;

    private readonly List<(Acao acao, ToggleButton botao)> _modos = [];
    private string _appsSig = "-";
    private bool _refreshQueued;

    public TvPage()
    {
        InitializeComponent();
        foreach (var id in new[] { "tv.alternar", "tv.so", "console.xbox", "console.steam", "console.sair" })
        {
            var a = Acoes.Buscar(id)!;
            var conteudo = Pecas.Linha((Pecas.Icone(a.Icone), "20"), (new TextBlock { Text = id == "tv.alternar" ? "TV ligada no PC" : a.Curto ?? a.Nome }, "*"));
            ButtonBase b = a.Ativa != null ? new ToggleButton() : new Button();
            b.Content = conteudo;
            b.Height = 44;
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Click += (_, _) => { Acoes.Executar(a.Id); Refresh(); };
            if (b is ToggleButton t) _modos.Add((a, t));
            Modos.Children.Add(b);
        }
        Loaded += (_, _) => { Bus.Changed += OnHub; Refresh(); };
        Unloaded += (_, _) => Bus.Changed -= OnHub;
    }

    private void OnHub()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Ui.Run(() => { _refreshQueued = false; Refresh(); });
    }

    private void Refresh()
    {
        Titulo.Text = RokuTv.Cfg.Nome.Length > 0 ? RokuTv.Cfg.Nome : "TV";
        Status.Text = RokuTv.Cfg.Tela.Length > 0 ? Acoes.Buscar("tv.alternar")!.Estado!() : "Falta escolher a tela da TV em Configurações";
        foreach (var (a, b) in _modos) (b.IsChecked, b.IsEnabled) = (a.Ativa!(), a.PodeUsar);
        MontarApps();
    }

    private void MontarApps()
    {
        var apps = RokuTv.Cfg.Apps.OrderByDescending(a => a.Entrada).ToList();
        string sig = string.Join("|", apps);
        if (sig == _appsSig) return;
        _appsSig = sig;
        Apps.Children.Clear();
        Apps.RowDefinitions.Clear();
        SemApps.Visibility = apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < apps.Count; i++)
        {
            var app = apps[i];
            if (i % 4 == 0) Apps.RowDefinitions.Add(new RowDefinition());
            FrameworkElement figura = app.Entrada || RokuTv.IconeDoApp(app.Id) is not { } icone ? Pecas.Icone("\uE7F4", 20)
                : IconeDaTv(icone);
            figura.HorizontalAlignment = HorizontalAlignment.Center;
            var nome = Pecas.Legenda(app.Nome, fraca: false);
            nome.TextWrapping = TextWrapping.NoWrap;
            nome.TextTrimming = TextTrimming.CharacterEllipsis;
            nome.HorizontalAlignment = HorizontalAlignment.Center;
            var b = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, Padding = new Thickness(6, 8, 6, 8),
                Content = new StackPanel { Spacing = 6, Children = { figura, nome } },
            };
            ToolTipService.SetToolTip(b, app.Nome);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, app.Nome);
            b.Click += (_, _) => Mandar(() => RokuTv.AbrirApp(app.Id));
            Grid.SetRow(b, i / 4);
            Grid.SetColumn(b, i % 4);
            Apps.Children.Add(b);
        }
    }

    // o desenho genérico fica por baixo: com a TV desligada, o ícone dela não chega
    private static Grid IconeDaTv(Uri endereco)
    {
        var imagem = new Image { Height = 40, Opacity = 0 };
        var generico = Pecas.Icone("\uE8A9", 20);
        generico.HorizontalAlignment = HorizontalAlignment.Center;
        imagem.ImageOpened += (_, _) => { imagem.Opacity = 1; generico.Visibility = Visibility.Collapsed; };
        imagem.Source = new BitmapImage(endereco) { DecodePixelHeight = 80 };
        return new Grid { Height = 40, Children = { generico, imagem } };
    }

    private void Tecla_Click(object sender, RoutedEventArgs e)
    {
        string tecla = (string)((FrameworkElement)sender).Tag;
        Mandar(() => RokuTv.Tecla(tecla));
    }

    private void Mandar(Func<string?> pedido)
    {
        // segurar uma tecla com a TV desligada juntaria pedidos que só acabariam muito depois de soltar
        if (_naFila >= MaximoNaFila) return;
        _naFila++;
        _fila = _fila.ContinueWith(_ =>
        {
            string? erro = pedido();
            Ui.Run(() => { _naFila--; MostrarErro(erro); });
        }, TaskScheduler.Default);
    }

    private void MostrarErro(string? erro)
    {
        Erro.Text = erro ?? "";
        Erro.Visibility = erro == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void Atualizar_Click(object sender, RoutedEventArgs e)
    {
        Atualizar.IsEnabled = false;
        MostrarErro(await Task.Run(() => RokuTv.Configurar(RokuTv.Cfg.Ip)));
        Atualizar.IsEnabled = true;
        Refresh();
    }

    private void Configurar_Click(object sender, RoutedEventArgs e) => App.OpenSettings("tv");

    private void Back_Click(object sender, RoutedEventArgs e) => App.Panel?.GoBack();
}
