using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;
using WinControl.Services;

namespace WinControl.Pages;

public sealed partial class ProjectPage : Page
{
    private bool _preenchendo;

    public ProjectPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => Atualizar();

    /// <summary>Lê de novo o modo e as telas: depois de qualquer mudança, o Windows pode ter ajustado outras coisas.</summary>
    private void Atualizar()
    {
        Task.Run(() =>
        {
            var modo = DisplayProjection.Current();
            var telas = TelasLigadas.Listar();
            Ui.Run(() => { ShowCurrent(modo); MostrarTelas(telas); });
        });
    }

    private void ShowCurrent(DisplayProjection.Mode? mode)
    {
        PcOnly.IsChecked = mode == DisplayProjection.Mode.PcScreenOnly;
        Extend.IsChecked = mode == DisplayProjection.Mode.Extend;
        SecondOnly.IsChecked = mode == DisplayProjection.Mode.SecondScreenOnly;
    }

    private void MostrarTelas(List<TelasLigadas.Tela> telas)
    {
        _preenchendo = true;
        Telas.Children.Clear();
        foreach (var t in telas)
        {
            var chave = new ToggleSwitch { Header = t.Nome, IsOn = t.Ligada, Tag = t.Id, OnContent = "Ligada", OffContent = "Desligada" };
            chave.Toggled += Tela_Toggled;
            Telas.Children.Add(chave);
        }
        _preenchendo = false;
    }

    private void Tela_Toggled(object sender, RoutedEventArgs e)
    {
        if (_preenchendo) return;
        var chave = (ToggleSwitch)sender;
        string id = (string)chave.Tag;
        bool ligar = chave.IsOn;
        chave.IsEnabled = false;
        Task.Run(() =>
        {
            var (ok, desc) = TelasLigadas.Definir(id, ligar);
            Thread.Sleep(800);   // o Windows leva um instante para refletir a nova topologia
            Ui.Run(() =>
            {
                TelasAviso.Text = ok ? "" : desc;
                TelasAviso.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
                Atualizar();
            });
        });
    }

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        var mode = Enum.Parse<DisplayProjection.Mode>((string)((ToggleButton)sender).Tag);
        Task.Run(() =>
        {
            bool ok = DisplayProjection.Apply(mode);
            Log.Write($"Projetar: {DisplayProjection.Label(mode)} ({(ok ? "ok" : "falhou")})");
            Thread.Sleep(800);   // o Windows leva um instante para refletir a nova topologia
            Ui.Run(Atualizar);
            Bus.Notify();
        });
    }

    private void Back_Click(object sender, RoutedEventArgs e) => App.Panel?.GoBack();
}
