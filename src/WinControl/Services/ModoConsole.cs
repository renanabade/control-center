using System.Diagnostics;

namespace WinControl.Services;

/// <summary>
/// Alterna entre Xbox (modo console para jogos já instalados) e Steam Big Picture (para instalar/gerenciar jogos),
/// garantindo automaticamente o modo Só TV para que a TV vire o monitor principal do Windows.
/// </summary>
public static class ModoConsole
{
    public static string Atual { get; private set; } = "nenhum";

    private const string XboxAumid = @"shell:AppsFolder\Microsoft.GamingApp_8wekyb3d8bbwe!Microsoft.Xbox.App";

    public static (bool ok, string desc) Abrir(string launcher, bool soTv = true)
    {
        var alvo = launcher.Trim().ToLowerInvariant();
        if (alvo is not ("xbox" or "steam"))
            return (false, $"Launcher inválido: '{launcher}'. Use 'xbox' ou 'steam'.");

        if (soTv && RokuTv.Cfg.Ativo)
            RokuTv.GarantirSoTv();

        try
        {
            if (alvo == "xbox")
            {
                if (Process.GetProcessesByName("steam").Length > 0)
                    AbrirUri("steam://close/bigpicture");

                Process.Start(new ProcessStartInfo("explorer.exe", XboxAumid) { UseShellExecute = true });
                Atual = "xbox";
                Log.Write("modo-console: Xbox aberto na TV");
                Bus.Notify();
                Ui.Run(() => App.Tray?.Balloon("Modo Console", "Xbox aberto na TV"));
                return (true, "Xbox aberto na TV");
            }
            else
            {
                AbrirUri("steam://open/bigpicture");
                Atual = "steam";
                Log.Write("modo-console: Steam Big Picture aberto na TV");
                Bus.Notify();
                Ui.Run(() => App.Tray?.Balloon("Modo Console", "Steam Big Picture aberto na TV"));
                return (true, "Steam Big Picture aberto na TV");
            }
        }
        catch (Exception e)
        {
            Log.Write($"modo-console: falha ao abrir {alvo}: {e.Message}");
            return (false, $"Falha ao abrir {alvo}: {e.Message}");
        }
    }

    public static (bool ok, string desc) Alternar(bool soTv = true) =>
        Abrir(Atual == "xbox" ? "steam" : "xbox", soTv);

    public static (bool ok, string desc) Sair(bool restaurarTelas = true)
    {
        try
        {
            if (Atual == "steam" && Process.GetProcessesByName("steam").Length > 0)
                AbrirUri("steam://close/bigpicture");
        }
        catch { }

        if (restaurarTelas && RokuTv.Cfg.Ativo)
            RokuTv.RestaurarTelas();

        Atual = "nenhum";
        Log.Write("modo-console: encerrado");
        Bus.Notify();
        Ui.Run(() => App.Tray?.Balloon("Modo Console", "Modo console encerrado"));
        return (true, "Modo console encerrado");
    }

    private static void AbrirUri(string uri) =>
        Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
}
