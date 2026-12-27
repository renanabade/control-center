using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinControl.Services;

namespace WinControl.Pages;

/// <summary>O que muda de um PC para outro: qual monitor gira, modelos de periféricos e pastas de jogos.</summary>
public sealed partial class ConfigAparelhosPage : Page
{
    private bool _preenchendo = true;
    private List<Services.Rotation.Tela> _telas = [];   // "Rotation" sozinho, numa página, é a propriedade de giro do próprio WinUI
    private List<TelasLigadas.Tela> _telasAtalho = [];

    public ConfigAparelhosPage()
    {
        InitializeComponent();
        Preencher();
        _preenchendo = false;
    }

    private void Avisar(InfoBarSeverity tipo, string texto)
    {
        Aviso.Severity = tipo;
        Aviso.Message = texto;
        Aviso.IsOpen = true;
    }

    private void Preencher()
    {
        _telas = Services.Rotation.Listar();
        string alvo = Conforto.Texto("monitor_girar");
        // o monitor escolhido pode estar desligado agora: continua na lista, para a escolha não se perder sozinha
        if (alvo.Length > 0 && _telas.All(t => !t.Id.Equals(alvo, StringComparison.OrdinalIgnoreCase)))
            _telas.Add(new(alvo, $"{alvo} (não conectado)"));
        Monitores.Items.Clear();
        // tela de notebook costuma não informar nome: aí o código do modelo aparece uma vez só
        foreach (var t in _telas) Monitores.Items.Add(t.Nome == t.Id ? $"Tela {t.Id}" : $"{t.Nome} ({t.Id})");
        Monitores.SelectedIndex = _telas.FindIndex(t => t.Id.Equals(alvo, StringComparison.OrdinalIgnoreCase));
        Monitores.PlaceholderText = _telas.Count == 1 ? "A única tela conectada" : "Escolha um monitor";
        Sentido.SelectedIndex = Conforto.Inteiro("girar_sentido", 90) == 270 ? 1 : 0;

        // aqui entram também as telas desligadas: é justamente para ligá-las de novo que o atalho existe
        _telasAtalho = TelasLigadas.Listar();
        string telaAlvo = Conforto.Texto("tela_alternar");
        if (telaAlvo.Length > 0 && _telasAtalho.All(t => !t.Id.Equals(telaAlvo, StringComparison.OrdinalIgnoreCase)))
            _telasAtalho.Add(new(telaAlvo, $"{telaAlvo} (não conectada)", false));
        TelaAtalho.Items.Clear();
        foreach (var t in _telasAtalho) TelaAtalho.Items.Add(t.Nome == t.Id ? $"Tela {t.Id}" : $"{t.Nome} ({t.Id})");
        TelaAtalho.SelectedIndex = _telasAtalho.FindIndex(t => t.Id.Equals(telaAlvo, StringComparison.OrdinalIgnoreCase));
        TelaAtalho.PlaceholderText = "Escolha uma tela";

        var achados = new List<string>();
        if (Perifericos.MouseOk) achados.Add(Perifericos.NomeMouse);
        if (Perifericos.TecladoOk) achados.Add(Perifericos.NomeTeclado);
        achados.AddRange(Perifericos.Dinamicos.Select(d => $"{d} (Iluminação Dinâmica)"));
        PerifericosLinha.Text = achados.Count > 0 ? $"Encontrados agora: {string.Join(", ", achados)}" : "Nenhum aparelho compatível encontrado agora.";
        MousesBox.Text = string.Join(", ", Perifericos.Cfg.MousesExtras);
        TecladosBox.Text = string.Join(", ", Perifericos.Cfg.TecladosExtras);

        PastasBox.Text = string.Join("\r", Jogos.Db.PastasExtras);
        ModoPadrao.Items.Clear();
        foreach (var m in Enum.GetValues<DualSense.Modo>()) ModoPadrao.Items.Add(DualSense.Label(m));
        ModoPadrao.SelectedIndex = Array.IndexOf(Enum.GetValues<DualSense.Modo>(), Jogos.Db.Padrao);
    }

    // ---------------- monitor ----------------
    private void Monitores_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_preenchendo || Monitores.SelectedIndex < 0) return;
        Conforto.Definir("monitor_girar", _telas[Monitores.SelectedIndex].Id);
    }

    private void Sentido_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_preenchendo) return;
        Conforto.Definir("girar_sentido", Sentido.SelectedIndex == 1 ? 270 : 90);
    }

    private void GirarAgora_Click(object sender, RoutedEventArgs e) => App.Tray?.RotateNow();

    private void TelaAtalho_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_preenchendo || TelaAtalho.SelectedIndex < 0) return;
        Conforto.Definir("tela_alternar", _telasAtalho[TelaAtalho.SelectedIndex].Id);
    }

    private void AbrirAtalhos_Click(object sender, RoutedEventArgs e) => App.OpenSettings("atalhos");

    // ---------------- periféricos ----------------
    private static List<string> Separar(string texto) =>
        texto.Split(new[] { ',', ';', ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();

    private void SalvarPerifericos_Click(object sender, RoutedEventArgs e)
    {
        var mouses = Separar(MousesBox.Text);
        var teclados = Separar(TecladosBox.Text);
        if (mouses.FirstOrDefault(i => !Perifericos.IdValido(i, comTransacao: true)) is { } m)
        {
            Avisar(InfoBarSeverity.Warning, $"\"{m}\" não está no formato 1532:0084:3F.");
            return;
        }
        if (teclados.FirstOrDefault(i => !Perifericos.IdValido(i, comTransacao: false)) is { } t)
        {
            Avisar(InfoBarSeverity.Warning, $"\"{t}\" não está no formato 320F:5000.");
            return;
        }
        Perifericos.Cfg.MousesExtras = mouses;
        Perifericos.Cfg.TecladosExtras = teclados;
        Perifericos.Changed();
        Avisar(InfoBarSeverity.Success, "Salvo. O app vai procurar estes aparelhos agora.");
    }

    // ---------------- jogos ----------------
    private void SalvarJogos_Click(object sender, RoutedEventArgs e)
    {
        var pastas = PastasBox.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
        if (pastas.FirstOrDefault(p => !Directory.Exists(p)) is { } faltando)
        {
            Avisar(InfoBarSeverity.Warning, $"A pasta \"{faltando}\" não existe.");
            return;
        }
        Jogos.Definir(pastas, Enum.GetValues<DualSense.Modo>()[Math.Max(0, ModoPadrao.SelectedIndex)]);
        Avisar(InfoBarSeverity.Success, "Salvo.");
    }
}
