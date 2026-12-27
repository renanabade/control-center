using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;
using WinControl.Services;

namespace WinControl.Pages;

/// <summary>Qualquer ação do catálogo em qualquer combinação do teclado ou do controle, e os comandos do próprio usuário.</summary>
public sealed partial class ConfigAtalhosPage : Page
{
    private List<AtalhosConf.Item> _atalhos = [];
    private string? _editando;     // nome do comando em edição

    public ConfigAtalhosPage()
    {
        InitializeComponent();
        Unloaded += (_, _) => Hotkeys.Pausado = false;
        _atalhos = AtalhosConf.Ler(Conforto.Conf["atalhos"]);
        MontarTudo();
    }

    private void MontarTudo()
    {
        MontarTeclado();
        MontarControle();
        MontarComandos();
    }

    private void Avisar(InfoBarSeverity tipo, string texto)
    {
        Aviso.Severity = tipo;
        Aviso.Message = texto;
        Aviso.IsOpen = true;
        Aviso.StartBringIntoView();
    }

    // ---------------- teclado ----------------
    private void MontarTeclado()
    {
        Teclado.Children.Clear();
        for (int i = 0; i < _atalhos.Count; i++)
        {
            int n = i;
            var seletor = new SeletorAcao();
            seletor.Mostrar(_atalhos[i].Acao);
            seletor.Escolhida += id => { _atalhos[n] = _atalhos[n] with { Acao = id }; GravarAtalhos(); };
            var teclas = new TextBox { Text = _atalhos[i].Teclas, IsReadOnly = true, PlaceholderText = "Clique e aperte" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(teclas, "Combinação de teclas");
            // o hook do teclado continua vendo tudo: apertar aqui uma combinação em uso não pode disparar a ação dela
            teclas.GotFocus += (_, _) => { Hotkeys.Pausado = true; teclas.PlaceholderText = "Aperte a combinação"; };
            teclas.LostFocus += (_, _) => { Hotkeys.Pausado = false; teclas.PlaceholderText = "Clique e aperte"; };
            teclas.PreviewKeyDown += (_, e) => Capturar(n, teclas, e);
            Teclado.Children.Add(Pecas.Linha((seletor, "3*"), (teclas, "2*"),
                (Pecas.BotaoIcone("\uE74D", "Remover o atalho", () => { _atalhos.RemoveAt(n); GravarAtalhos(); MontarTeclado(); }), "auto")));
        }
        if (_atalhos.Count == 0) Teclado.Children.Add(Pecas.Legenda("Nenhum atalho."));
    }

    // a linha nova só tem ação ou só tem teclas por um instante: sem ação, ela não é gravada
    private void GravarAtalhos() => Conforto.Definir("atalhos", AtalhosConf.Gravar(_atalhos.Where(a => a.Acao.Length > 0)));

    private void NovoAtalho_Click(object sender, RoutedEventArgs e)
    {
        _atalhos.Add(new("", ""));
        MontarTeclado();
    }

    private static bool Segurando(VirtualKey k) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(CoreVirtualKeyStates.Down);

    private void Capturar(int n, TextBox caixa, KeyRoutedEventArgs e)
    {
        var k = e.Key;
        bool win = Segurando(VirtualKey.LeftWindows) || Segurando(VirtualKey.RightWindows);
        var t = new Teclas(Segurando(VirtualKey.Control), Segurando(VirtualKey.Menu), Segurando(VirtualKey.Shift), win, (int)k);
        if (k == VirtualKey.Tab && !t.Ctrl && !t.Alt && !t.Win) return;   // Tab e Shift+Tab continuam saindo do campo
        e.Handled = true;
        if (k == VirtualKey.Escape && !t.TemModificador) { caixa.Text = _atalhos[n].Teclas; return; }
        if (k is VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
            or VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift or VirtualKey.LeftWindows or VirtualKey.RightWindows) return;
        if (t.Problema() is { } problema) { Avisar(InfoBarSeverity.Warning, problema); return; }

        string texto = t.ToString();
        if (_atalhos.Where((a, i) => i != n && a.Teclas.Equals(texto, StringComparison.OrdinalIgnoreCase)).FirstOrDefault() is { } outro)
        {
            Avisar(InfoBarSeverity.Warning, $"{texto} já é o atalho de \"{Acoes.Buscar(outro.Acao)?.Nome ?? "outra ação"}\".");
            return;
        }
        caixa.Text = texto;
        _atalhos[n] = _atalhos[n] with { Teclas = texto };
        GravarAtalhos();
        if (t.ComumEmProgramas) Avisar(InfoBarSeverity.Informational, $"{texto} salvo. Muitos programas já usam essa combinação, e ela vai fazer as duas coisas.");
        else Aviso.IsOpen = false;
    }

    // ---------------- controle ----------------
    private void MontarControle()
    {
        Controle.Children.Clear();
        foreach (var g in Gestos.Todos)
        {
            var seletor = new SeletorAcao { AceitaNenhuma = true, Convite = "Nenhuma" };
            seletor.Mostrar(DualSense.AcaoDoGesto(g.Id));
            seletor.Escolhida += id => DualSense.DefinirGesto(g.Id, id);
            Controle.Children.Add(Pecas.Linha((new TextBlock { Text = g.Nome, VerticalAlignment = VerticalAlignment.Center }, "2*"), (seletor, "3*")));
        }
    }

    private void RestaurarGestos_Click(object sender, RoutedEventArgs e)
    {
        DualSense.RestaurarGestos();
        MontarControle();
    }

    // ---------------- comandos ----------------
    private void MontarComandos()
    {
        var lista = Acoes.Comandos;
        Comandos.Children.Clear();
        foreach (var c in lista)
        {
            var textos = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textos.Children.Add(new TextBlock { Text = c.Nome });
            textos.Children.Add(Pecas.Legenda($"{c.Alvo} {c.Argumentos}".Trim()));
            Comandos.Children.Add(Pecas.Linha((Pecas.Icone("\uE756"), "24"), (textos, "*"),
                (Pecas.BotaoIcone("\uE768", "Testar", () => Acoes.Executar("comando:" + c.Nome)), "auto"),
                (Pecas.BotaoIcone("\uE70F", "Editar", () => Editar(c)), "auto"),
                (Pecas.BotaoIcone("\uE74D", "Remover", () => { Acoes.GravarComandos(lista.Where(x => x != c)); Editar(null); MontarTudo(); }), "auto")));
        }
    }

    private void Editar(Comando? c)
    {
        _editando = c?.Nome;
        NomeComando.Text = c?.Nome ?? "";
        AlvoComando.Text = c?.Alvo ?? "";
        ArgumentosComando.Text = c?.Argumentos ?? "";
        SalvarComando.Content = c == null ? "Adicionar comando" : "Salvar comando";
        CancelarComando.Visibility = c == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SalvarComando_Click(object sender, RoutedEventArgs e)
    {
        var novo = new Comando(NomeComando.Text.Trim(), AlvoComando.Text.Trim().Trim('"'), ArgumentosComando.Text.Trim());
        if (novo.Nome.Length == 0 || novo.Alvo.Length == 0) { Avisar(InfoBarSeverity.Warning, "Preencha o nome e o que abrir."); return; }
        var lista = Acoes.Comandos;
        if (lista.Any(c => c.Nome != _editando && c.Nome.Equals(novo.Nome, StringComparison.OrdinalIgnoreCase))) { Avisar(InfoBarSeverity.Warning, "Já existe um comando com este nome."); return; }

        int i = lista.FindIndex(c => c.Nome == _editando);
        if (i >= 0) lista[i] = novo; else lista.Add(novo);
        Acoes.GravarComandos(lista);
        if (i >= 0)
        {
            Acoes.Renomear("comando:" + _editando, "comando:" + novo.Nome);
            _atalhos = _atalhos.Select(a => a.Acao == "comando:" + _editando ? a with { Acao = "comando:" + novo.Nome } : a).ToList();
        }
        Editar(null);
        MontarTudo();
        Avisar(InfoBarSeverity.Success, $"\"{novo.Nome}\" salvo. Já dá para usá-lo num atalho, no controle ou no painel.");
    }

    private void CancelarComando_Click(object sender, RoutedEventArgs e) => Editar(null);

    private async void Procurar_Click(object sender, RoutedEventArgs e)
    {
        if (App.Settings == null) return;
        try
        {
            var seletor = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(App.Settings.AppWindow.Id);
            seletor.FileTypeFilter.Add("*");
            if (await seletor.PickSingleFileAsync() is not { } arquivo) return;
            AlvoComando.Text = arquivo.Path;
            if (NomeComando.Text.Trim().Length == 0) NomeComando.Text = Path.GetFileNameWithoutExtension(arquivo.Path);
        }
        catch (Exception erro)
        {
            Log.Write($"seletor de arquivo: {erro.Message}");
            Avisar(InfoBarSeverity.Warning, "O Windows não abriu a janela de arquivos. Cole o caminho no campo.");
        }
    }
}
