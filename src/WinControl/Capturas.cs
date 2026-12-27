#if DEBUG
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WinControl.Pages;
using WinControl.Services;
using Dr = System.Drawing;

namespace WinControl;

/// <summary>
/// Só no Debug: --capturas=pasta grava uma imagem de cada tela, nos dois temas, com dados de mentira e sem ligar nenhum serviço
/// (lâmpada, TV, controle, teclado). Exige CONTROL_CENTER_DIR, para nunca encostar na configuração de verdade.
/// </summary>
internal static class Capturas
{
    /// <summary>As janelas ficam fora da tela e não tomam o foco de quem está usando o PC.</summary>
    public static bool Ativa { get; private set; }

    public static async void Iniciar(string pasta)
    {
        int codigo = 1;
        try
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CONTROL_CENTER_DIR"))) return;
            Ativa = true;
            Directory.CreateDirectory(pasta);
            Ui.Queue = DispatcherQueue.GetForCurrentThread();
            RokuTv.SemVigia = true;
            Conforto.Load();
            Lamp.Load();
            AudioSel.Load();
            RokuTv.Start();
            // CAPTURA_TV: uma TV de mentira neste endereço, para exercitar a configuração de ponta a ponta
            if (Environment.GetEnvironmentVariable("CAPTURA_TV") is { Length: > 0 } tv)
            {
                Log.Write($"captura: configurar TV -> {await Task.Run(() => RokuTv.Configurar(tv)) ?? "ok"}");
                Log.Write($"captura: tecla -> {await Task.Run(() => RokuTv.Tecla("VolumeUp")) ?? "ok"}");
                Log.Write($"captura: app -> {await Task.Run(() => RokuTv.AbrirApp("12")) ?? "ok"}");
            }
            foreach (var l in Lamp.Aqui) (l.Cur.On, l.Cur.Online, l.Cur.B, l.Cur.T) = (true, true, 60, 35);
            Screens.Simular([new() { Key = "a", Name = "Notebook", Kind = "wmi", Value = 70 }, new() { Key = "b", Name = "Monitor da mesa", Value = 45 }, new() { Key = "c", Name = "Monitor vertical", Value = 45 }]);

            if (Environment.GetCommandLineArgs().Contains("--demo"))
            {
                // fica aberto para um teste clicar nele de fora, por no máximo um minuto e meio
                App.OpenSettings("atalhos");
                App.OpenPanel().ShowNearTray();
                await Task.Delay(TimeSpan.FromSeconds(90));
                codigo = 0;
                return;
            }

            foreach (bool escuro in new[] { true, false })
            {
                Theme.Forcado = escuro;
                string sufixo = escuro ? "escuro" : "claro";
                var painel = App.OpenPanel();
                painel.ShowNearTray();
                foreach (var tipo in new[] { typeof(MainPage), typeof(LampPage), typeof(TvPage), typeof(ProjectPage), typeof(DualSensePage), typeof(PerifericosPage) })
                {
                    if (tipo != typeof(MainPage)) painel.OpenPage(tipo);
                    await Gravar((FrameworkElement)painel.Content, Path.Combine(pasta, $"painel-{tipo.Name}-{sufixo}"), escuro);
                    if (tipo != typeof(MainPage)) painel.GoBack();
                    await Task.Delay(300);
                }
                foreach (var aba in new[] { "geral", "painel", "atalhos", "lampada", "cenas", "tv", "aparelhos", "api" })
                {
                    App.OpenSettings(aba);
                    await Gravar((FrameworkElement)App.Settings!.Content, Path.Combine(pasta, $"config-{aba}-{sufixo}"), escuro);
                }
                App.Settings!.Close();
            }
            codigo = 0;
        }
        catch (Exception e) { Log.Write($"capturas: {e}"); }
        finally { Environment.Exit(codigo); }
    }

    private static async Task Gravar(FrameworkElement raiz, string arquivo, bool escuro)
    {
        await Task.Delay(600);
        await Imagem(raiz, arquivo + ".png", escuro);
        var rolagem = Descer(raiz).OfType<ScrollViewer>().Where(s => s.ScrollableHeight > 1 && s.ActualWidth > 300).MaxBy(s => s.ScrollableHeight);
        for (int i = 1; rolagem != null && i < 6 && rolagem.VerticalOffset < rolagem.ScrollableHeight - 1; i++)
        {
            rolagem.ChangeView(null, rolagem.VerticalOffset + rolagem.ViewportHeight, null, true);
            await Task.Delay(300);
            await Imagem(raiz, $"{arquivo}-{i}.png", escuro);
        }
    }

    private static IEnumerable<DependencyObject> Descer(DependencyObject o)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var f = VisualTreeHelper.GetChild(o, i);
            yield return f;
            foreach (var n in Descer(f)) yield return n;
        }
    }

    private static async Task Imagem(FrameworkElement raiz, string arquivo, bool escuro)
    {
        var alvo = new RenderTargetBitmap();
        await alvo.RenderAsync(raiz);
        byte[] px = (await alvo.GetPixelsAsync()).ToArray();
        // o fundo da janela é do Windows (acrílico) e não sai na captura: entra uma cor parecida
        int fundo = escuro ? 32 : 243;
        for (int i = 0; i < px.Length; i += 4)
        {
            int falta = 255 - px[i + 3];
            for (int c = 0; c < 3; c++) px[i + c] = (byte)Math.Min(255, px[i + c] + fundo * falta / 255);
            px[i + 3] = 255;
        }
        using var bmp = new Dr.Bitmap(alvo.PixelWidth, alvo.PixelHeight, Dr.Imaging.PixelFormat.Format32bppArgb);
        var area = bmp.LockBits(new(0, 0, bmp.Width, bmp.Height), Dr.Imaging.ImageLockMode.WriteOnly, bmp.PixelFormat);
        System.Runtime.InteropServices.Marshal.Copy(px, 0, area.Scan0, px.Length);
        bmp.UnlockBits(area);
        bmp.Save(arquivo);
    }
}
#endif
