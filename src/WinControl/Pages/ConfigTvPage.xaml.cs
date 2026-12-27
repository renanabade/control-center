using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinControl.Services;

namespace WinControl.Pages;

/// <summary>A TV e as saídas de som, que antes só se ajustavam editando tv.json e audio.json.</summary>
public sealed partial class ConfigTvPage : Page
{
    private bool _preenchendo = true;
    private List<TelasLigadas.Tela> _telas = [];
    private List<AppTv> _entradas = [];
    private static readonly AppTv[] EntradasPadrao = [.. Enumerable.Range(1, 4).Select(i => new AppTv($"tvinput.hdmi{i}", $"HDMI {i}", true))];

    public ConfigTvPage()
    {
        InitializeComponent();
        Preencher();
    }

    private void Avisar(InfoBarSeverity tipo, string texto)
    {
        Aviso.Severity = tipo;
        Aviso.Message = texto;
        Aviso.IsOpen = true;
    }

    private void Preencher()
    {
        _preenchendo = true;
        var c = RokuTv.Cfg;
        bool configurada = c.Ip.Length > 0;
        TvLinha.Text = configurada
            ? $"{(c.Nome.Length > 0 ? c.Nome : "TV")} em {c.Ip}" + (c.Apps.Count > 0 ? $" · {c.Apps.Count(a => !a.Entrada)} apps" : "")
            : "Com a TV ligada e na mesma rede do PC, o app acha o endereço, as entradas e os aplicativos sozinho.";
        Procurar.Content = configurada ? "Procurar de novo" : "Procurar minha TV";
        Remoto.Visibility = TvOpcoes.Visibility = configurada ? Visibility.Visible : Visibility.Collapsed;
        Remoto.IsEnabled = c.Ativo;
        Ip.Text = c.Ip;
        TvAtiva.IsOn = c.Ativo;

        _telas = TelasLigadas.Listar();
        int tela = _telas.FindIndex(t => t.Id.Equals(c.Tela, StringComparison.OrdinalIgnoreCase));
        if (tela < 0 && c.Tela.Length > 0) tela = _telas.FindIndex(t => t.Nome.Contains(c.Tela, StringComparison.OrdinalIgnoreCase));
        if (tela < 0 && c.Tela.Length > 0)
        {
            _telas.Add(new(c.Tela, $"{c.Tela} (não conectada)", false));
            tela = _telas.Count - 1;
        }
        Encher(Tela, _telas.Select(t => t.Nome == t.Id || t.Nome.StartsWith(t.Id) ? t.Nome : $"{t.Nome} ({t.Id})"), tela);

        // a TV diz o nome que você deu a cada entrada; sem essa lista, valem os nomes do conector
        _entradas = c.Apps.Where(a => a.Entrada).ToList();
        if (_entradas.Count == 0) _entradas = [.. EntradasPadrao];
        foreach (var id in new[] { c.HdmiPc, c.HdmiOutro })
            if (id.Length > 0 && _entradas.All(e => e.Id != id)) _entradas.Add(EntradasPadrao.FirstOrDefault(e => e.Id == id) ?? new(id, id, true));
        string Nome(AppTv e) => EntradasPadrao.FirstOrDefault(p => p.Id == e.Id) is { } p && p.Nome != e.Nome ? $"{e.Nome} ({p.Nome})" : e.Nome;
        Encher(EntradaPc, _entradas.Select(Nome), _entradas.FindIndex(e => e.Id == c.HdmiPc));
        Encher(EntradaOutro, _entradas.Select(Nome), _entradas.FindIndex(e => e.Id == c.HdmiOutro));

        var sons = AudioSel.ListarNomes().ToList();
        Encher(SomTv, sons.Prepend("Não trocar"), 1 + sons.FindIndex(s => s.Equals(c.AudioTv, StringComparison.OrdinalIgnoreCase)));

        SomAtivo.IsOn = AudioSel.Cfg.Ativo;
        SomExterno.Visibility = AudioSel.Cfg.Comando.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        MontarSaidas();
        _preenchendo = false;
    }

    private static void Encher(ComboBox caixa, IEnumerable<string> itens, int escolhido)
    {
        caixa.Items.Clear();
        foreach (var i in itens) caixa.Items.Add(i);
        caixa.SelectedIndex = escolhido;
    }

    // ---------------- TV ----------------
    private void Procurar_Click(object sender, RoutedEventArgs e) => Configurar(null);

    private void UsarIp_Click(object sender, RoutedEventArgs e)
    {
        if (Ip.Text.Trim().Length > 0) Configurar(Ip.Text);
    }

    private async void Configurar(string? ip)
    {
        Procurar.IsEnabled = UsarIp.IsEnabled = false;
        Girando.IsActive = true;
        string? erro;
        try { erro = await Task.Run(() => RokuTv.Configurar(ip)); }
        catch (Exception ex) { Log.Write($"procura da TV: {ex}"); erro = "Não consegui procurar a TV. O motivo está no log."; }
        Girando.IsActive = false;
        Procurar.IsEnabled = UsarIp.IsEnabled = true;
        Preencher();
        if (erro != null) Avisar(InfoBarSeverity.Warning, erro);
        else Avisar(InfoBarSeverity.Success, RokuTv.Cfg.Tela.Length > 0 ? "TV configurada." : "TV encontrada. Falta escolher qual tela do Windows é ela.");
    }

    private void TvAtiva_Toggled(object sender, RoutedEventArgs e)
    {
        if (_preenchendo) return;
        RokuTv.Definir(c => c.Ativo = TvAtiva.IsOn);
        Remoto.IsEnabled = TvAtiva.IsOn;
    }

    private void Tela_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_preenchendo && Tela.SelectedIndex >= 0) RokuTv.Definir(c => c.Tela = _telas[Tela.SelectedIndex].Id);
    }

    private void Entrada_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_preenchendo || EntradaPc.SelectedIndex < 0 || EntradaOutro.SelectedIndex < 0) return;
        string pc = _entradas[EntradaPc.SelectedIndex].Id, outro = _entradas[EntradaOutro.SelectedIndex].Id;
        RokuTv.Definir(c => { c.HdmiPc = pc; c.HdmiOutro = outro; });
        if (pc == outro) Avisar(InfoBarSeverity.Warning, "As duas entradas estão iguais: desligar a tela da TV não teria para onde mandá-la.");
        else Aviso.IsOpen = false;
    }

    private void SomTv_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_preenchendo && SomTv.SelectedIndex >= 0) RokuTv.Definir(c => c.AudioTv = SomTv.SelectedIndex == 0 ? "" : (string)SomTv.SelectedItem);
    }

    private void Remoto_Click(object sender, RoutedEventArgs e) => Acoes.Executar("tv.controle");

    // ---------------- som ----------------
    private void MontarSaidas()
    {
        Saidas.Children.Clear();
        var lista = AudioSel.Cfg.Saidas;
        for (int i = 0; i < lista.Count; i++)
        {
            int n = i;
            var s = lista[i];
            var nome = new TextBox { Text = s.Nome, PlaceholderText = "Nome" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(nome, "Nome da saída");
            nome.LostFocus += (_, _) => Renomear(s, nome);
            var aparelho = Pecas.Legenda(s.MatchNome);
            aparelho.VerticalAlignment = VerticalAlignment.Center;
            var subir = Pecas.BotaoIcone("\uE70E", "Subir", () => { AudioSel.Definir(c => Pecas.Mover(c.Saidas, n, n - 1)); Preencher(); });
            subir.IsEnabled = i > 0;
            Saidas.Children.Add(Pecas.Linha((nome, "2*"), (aparelho, "3*"), (subir, "auto"),
                (Pecas.BotaoIcone("\uE74D", "Remover", () => { AudioSel.Definir(c => c.Saidas.Remove(s)); Preencher(); }), "auto")));
        }
        if (lista.Count == 0) Saidas.Children.Add(Pecas.Legenda("Nenhuma saída escolhida."));
    }

    private void Renomear(AudioSel.Saida s, TextBox caixa)
    {
        string novo = caixa.Text.Trim(), velho = s.Nome;
        if (novo == velho || !AudioSel.Cfg.Saidas.Contains(s)) return;
        if (novo.Length == 0 || AudioSel.Cfg.Saidas.Any(x => x != s && x.Nome.Equals(novo, StringComparison.OrdinalIgnoreCase)))
        {
            caixa.Text = velho;
            Avisar(InfoBarSeverity.Warning, "Cada saída precisa de um nome só dela.");
            return;
        }
        AudioSel.Definir(_ => s.Nome = novo);
        Acoes.Renomear("audio:" + velho, "audio:" + novo);
        if (RokuTv.Cfg.AudioTv == velho) RokuTv.Definir(c => c.AudioTv = novo);
        Preencher();
    }

    private void SomAtivo_Toggled(object sender, RoutedEventArgs e)
    {
        if (_preenchendo) return;
        bool ligar = SomAtivo.IsOn;
        AudioSel.Definir(c =>
        {
            c.Ativo = ligar;
            // ligou sem ter escolhido nada: começa com tudo que o Windows vê, e é só tirar o que não serve
            if (ligar && c.Saidas.Count == 0) c.Saidas.AddRange(AudioSel.Dispositivos().Select(Nova));
        });
        Preencher();
    }

    private static AudioSel.Saida Nova(string aparelho)
    {
        // "Alto-falantes (Realtek(R) Audio)": o começo basta, a menos que já esteja em uso
        string curto = aparelho.Split(" (")[0].Trim();
        bool livre = curto.Length > 0 && AudioSel.Dispositivos().Count(d => d.Split(" (")[0].Trim() == curto) < 2 && AudioSel.Cfg.Saidas.All(s => s.Nome != curto);
        return new() { Nome = livre ? curto : aparelho, MatchNome = aparelho };
    }

    private void NovaSaida_Opening(object sender, object e)
    {
        NovaSaidaMenu.Items.Clear();
        foreach (var d in AudioSel.Dispositivos().Where(d => AudioSel.Cfg.Saidas.All(s => s.MatchNome.Length == 0 || !d.Contains(s.MatchNome, StringComparison.OrdinalIgnoreCase))))
        {
            var it = new MenuFlyoutItem { Text = d };
            it.Click += (_, _) => { var nova = Nova(d); AudioSel.Definir(c => c.Saidas.Add(nova)); Preencher(); };
            NovaSaidaMenu.Items.Add(it);
        }
        if (NovaSaidaMenu.Items.Count == 0) NovaSaidaMenu.Items.Add(new MenuFlyoutItem { Text = "O Windows não vê outra saída agora", IsEnabled = false });
    }
}
