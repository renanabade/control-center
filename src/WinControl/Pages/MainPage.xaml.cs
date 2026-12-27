using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;
using WinControl.Services;

namespace WinControl.Pages;

public sealed partial class MainPage : Page
{
    private bool _updating;
    private bool _refreshQueued;
    private string _slidersSig = "", _scenesSig = "";
    private readonly Dictionary<string, (Slider slider, TextBlock text)> _rows = new();
    private readonly Dictionary<string, ToggleButton> _sceneButtons = new();
    private readonly List<(Acao acao, ButtonBase botao, TextBlock estado)> _blocos = [];
    private string _blocosSig = "";

    public MainPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        Loaded += (_, _) => { Bus.Changed += OnHub; Refresh(); };
        Unloaded += (_, _) => Bus.Changed -= OnHub;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => Refresh();

    private void OnHub()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Ui.Run(() => { _refreshQueued = false; Refresh(); });
    }

    // ---------------- estado -> interface ----------------
    private void Refresh()
    {
        _updating = true;
        try
        {
            MontarBlocos();
            BuildScenes();
            BuildSliders();
        }
        finally { _updating = false; }
    }

    // ---------------- blocos escolhidos pelo usuário ----------------
    private const int PorLinha = 3;

    private void MontarBlocos()
    {
        // o que não existe mais, ou nunca vai existir neste PC (nenhum mouse com luz), não ocupa lugar; o que só falta configurar, sim
        var acoes = Acoes.Painel.Select(Acoes.Buscar).OfType<Acao>().Where(a => a.PodeUsar || a.Aba != null).ToList();
        string sig = string.Join("|", acoes.Select(a => $"{a.Id}:{a.Nome}:{a.PodeUsar}{Hotkeys.Sufixo(a.Id)}"));
        if (sig != _blocosSig)
        {
            _blocosSig = sig;
            _blocos.Clear();
            Blocos.Children.Clear();
            Blocos.RowDefinitions.Clear();
            Blocos.ColumnDefinitions.Clear();
            for (int i = 0; i < PorLinha; i++) Blocos.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < acoes.Count; i++)
            {
                if (i % PorLinha == 0) Blocos.RowDefinitions.Add(new RowDefinition());
                var bloco = Bloco(acoes[i]);
                Grid.SetRow(bloco, i / PorLinha);
                Grid.SetColumn(bloco, i % PorLinha);
                Blocos.Children.Add(bloco);
            }
            SemBlocos.Visibility = acoes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var (a, botao, estado) in _blocos)
        {
            bool pode = a.PodeUsar;
            if (botao is ToggleButton t) t.IsChecked = pode && a.Ativa!();
            estado.Text = pode ? a.Estado?.Invoke() ?? "" : "Configurar";
            estado.Visibility = estado.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private FrameworkElement Bloco(Acao a)
    {
        bool pode = a.PodeUsar, temPagina = pode && a.Pagina != null;
        var estado = Pecas.Legenda("");
        estado.TextWrapping = TextWrapping.NoWrap;
        estado.TextTrimming = TextTrimming.CharacterEllipsis;
        var nome = new TextBlock { Text = a.Curto ?? a.Nome, TextTrimming = TextTrimming.CharacterEllipsis };
        var textos = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { nome, estado } };

        ButtonBase botao = a.Ativa != null ? new ToggleButton() : new Button();
        botao.Content = Pecas.Linha((Pecas.Icone(a.Icone, 18), "auto"), (textos, "*"));
        botao.HorizontalAlignment = HorizontalAlignment.Stretch;
        botao.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        botao.Height = 56;
        botao.Padding = new Thickness(12, 4, 8, 4);
        botao.CornerRadius = temPagina ? new CornerRadius(6, 0, 0, 6) : new CornerRadius(6);
        botao.ContextFlyout = MenuDoBloco(a.Id);
        ToolTipService.SetToolTip(botao, a.Nome + Hotkeys.Sufixo(a.Id) + "\nBotão direito: mudar de lugar ou tirar");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(botao, a.Nome);
        botao.Click += (_, _) =>
        {
            if (!pode) { App.OpenSettings(a.Aba!); return; }
            Core.Touch();
            Acoes.Executar(a.Id).ContinueWith(_ => Bus.Notify());
            Refresh();
        };
        _blocos.Add((a, botao, estado));
        if (!temPagina) return botao;

        var seta = new Button { Style = Pecas.Estilo("TileChevronStyle"), Height = 56, CornerRadius = new CornerRadius(0, 6, 6, 0), Content = Pecas.Icone("\uE76C", 12) };
        ToolTipService.SetToolTip(seta, $"{a.Nome}: mais opções");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(seta, $"{a.Nome}: mais opções");
        seta.Click += (_, _) => App.Panel?.OpenPage(a.Pagina!);
        var g = Pecas.Linha((botao, "*"), (seta, "auto"));
        g.ColumnSpacing = 1;
        return g;
    }

    private static MenuFlyout MenuDoBloco(string id)
    {
        var menu = new MenuFlyout();
        void Item(string texto, string glifo, Action acao)
        {
            var it = new MenuFlyoutItem { Text = texto, Icon = new FontIcon { Glyph = glifo } };
            it.Click += (_, _) => acao();
            menu.Items.Add(it);
        }
        void Mover(int passo)
        {
            var lista = Acoes.Painel;
            int i = lista.IndexOf(id);
            if (i >= 0 && Pecas.Mover(lista, i, i + passo)) Acoes.GravarPainel(lista);
        }
        Item("Mover para antes", "\uE76B", () => Mover(-1));
        Item("Mover para depois", "\uE76C", () => Mover(1));
        Item("Tirar do painel", "\uE77A", () => Acoes.GravarPainel(Acoes.Painel.Where(x => x != id)));
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Personalizar o painel", "\uE70F", () => App.OpenSettings("painel"));
        return menu;
    }

    private void Personalizar_Click(object sender, RoutedEventArgs e) => App.OpenSettings("painel");

    private void BuildScenes()
    {
        var cenas = Conforto.Cenas.OfType<JsonObject>().ToList();
        string sig = string.Join("|", cenas.Select(x => $"{x["nome"]}:{Conforto.Describe(x)}"));
        if (sig != _scenesSig)
        {
            _scenesSig = sig;
            Scenes.Children.Clear();
            Scenes.RowDefinitions.Clear();
            Scenes.ColumnDefinitions.Clear();
            _sceneButtons.Clear();
            CenasBox.Visibility = cenas.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            int porLinha = Math.Clamp(cenas.Count, 1, 4);
            for (int i = 0; i < porLinha; i++) Scenes.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < cenas.Count; i++)
            {
                string nome = cenas[i]["nome"]?.ToString() ?? "?";
                if (i % porLinha == 0) Scenes.RowDefinitions.Add(new RowDefinition());
                var btn = new ToggleButton
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(4, 10, 4, 10),
                    Content = new StackPanel
                    {
                        Spacing = 4,
                        Children =
                        {
                            new FontIcon { Glyph = Ui.SceneGlyph(nome), FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center },
                            new TextBlock { Text = nome, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] },
                        },
                    },
                };
                ToolTipService.SetToolTip(btn, $"{Conforto.Describe(cenas[i])}{Hotkeys.Sufixo("cena:" + nome)}\nBotão direito: editar");
                btn.ContextFlyout = SceneMenu(nome, cenas[i]["tema"]?.ToString(), cenas[i]["luz_noturna"]?.GetValue<bool>());
                btn.Click += (_, _) =>
                {
                    Conforto.Cena = nome;
                    Refresh();
                    Task.Run(() => Conforto.ApplyScene(nome));
                };
                Grid.SetRow(btn, i / porLinha);
                Grid.SetColumn(btn, i % porLinha);
                Scenes.Children.Add(btn);
                _sceneButtons[nome] = btn;
            }
        }
        foreach (var (nome, btn) in _sceneButtons) btn.IsChecked = Conforto.Cena == nome;   // só uma marcada
    }

    /// <summary>Botão direito numa cena: escolher o tema dela ou gravar nela o estado atual.</summary>
    private static MenuFlyout SceneMenu(string nome, string? tema, bool? nightLight)
    {
        var menu = new MenuFlyout();
        foreach (var (label, value) in new[] { ("Tema escuro", "escuro"), ("Tema claro", "claro"), ("Não mudar o tema", (string?)null) })
        {
            var it = new RadioMenuFlyoutItem { Text = label, GroupName = "tema", IsChecked = tema == value };
            it.Click += (_, _) => Conforto.SetSceneTheme(nome, value);
            menu.Items.Add(it);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var nl = new ToggleMenuFlyoutItem { Text = "Ligar a Luz Noturna", IsChecked = nightLight == true };
        nl.Click += (_, _) => Conforto.SetSceneNightLight(nome, nl.IsChecked);
        menu.Items.Add(nl);
        menu.Items.Add(new MenuFlyoutSeparator());
        var save = new MenuFlyoutItem { Text = "Salvar estado atual nesta cena", Icon = new FontIcon { Glyph = "" } };
        save.Click += (_, _) => Conforto.SaveSceneFromCurrent(nome);
        menu.Items.Add(save);
        return menu;
    }

    private void BuildSliders()
    {
        var mons = Screens.Monitors;
        bool temLamp = Lamp.Todas.Count > 0;
        string sig = $"{(temLamp ? "lamp" : "nolamp")}|" + string.Join("|", mons.Select(m => $"{m.Key}:{m.Name}:{m.Ok}"));
        if (sig != _slidersSig)
        {
            _slidersSig = sig;
            Sliders.Children.Clear();
            Sliders.RowDefinitions.Clear();
            _rows.Clear();
            if (temLamp)
            {
                AddRow("lamp", "Lâmpada", "", enabled: true, v => Core.SetLampBrightness(v), min: 1);
            }
            else
            {
                var cfgBtn = new HyperlinkButton
                {
                    Content = "Configurar lâmpada →",
                    Padding = new Thickness(0, 2, 0, 2),
                };
                cfgBtn.Click += (_, _) => App.OpenSettings("lampada");
                PorNaGrade(cfgBtn);
            }
            foreach (var m in mons)
            {
                string key = m.Key;
                AddRow(key, m.Ok ? m.Name : $"{m.Name} (sem DDC/CI)", m.Kind == "wmi" ? "" : "",
                       m.Ok, v => Core.SetScreenBrightness(v, key));
            }
        }
        if (temLamp)
        {
            var c = Lamp.Cur;
            SetRow("lamp", c.B, c.On && c.Online);
        }
        foreach (var m in mons) SetRow(m.Key, m.Value ?? 0, m.Ok);
    }

    private void PorNaGrade(FrameworkElement e)
    {
        int i = Sliders.Children.Count;
        if (i % 2 == 0) Sliders.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(e, i / 2);
        Grid.SetColumn(e, i % 2);
        Sliders.Children.Add(e);
    }

    private void AddRow(string id, string label, string glyph, bool enabled, Action<int> onChange, int min = 0)
    {
        var slider = new Slider { Minimum = min, Maximum = 100, IsEnabled = enabled, VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Width = 40, TextAlignment = Microsoft.UI.Xaml.TextAlignment.Right };
        slider.ValueChanged += (_, e) => { if (!_updating) { text.Text = $"{(int)e.NewValue}%"; onChange((int)e.NewValue); } };
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon { Glyph = glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(slider, 1); Grid.SetColumn(text, 2);
        row.Children.Add(icon); row.Children.Add(slider); row.Children.Add(text);
        PorNaGrade(new StackPanel
        {
            Spacing = 0,
            Children =
            {
                new TextBlock { Text = label, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Opacity = 0.72, TextTrimming = TextTrimming.CharacterEllipsis },
                row,
            },
        });
        _rows[id] = (slider, text);
    }

    private void SetRow(string id, int value, bool enabled)
    {
        if (!_rows.TryGetValue(id, out var r)) return;
        r.slider.IsEnabled = enabled;
        if ((int)r.slider.Value != value) r.slider.Value = value;
        r.text.Text = enabled ? $"{value}%" : "—";
    }
}
