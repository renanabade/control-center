namespace WinControl.Services;

/// <summary>Programas que têm cara de jogo para o modo automático do DualSense, mas não são.</summary>
public static class NaoEhJogo
{
    // moram na pasta do jogo, com nomes que variam: basta conter
    private static readonly string[] Partes =
    [
        "launcher", "crash", "anticheat", "easyanticheat", "beservice", "battleye", "unins", "setup", "redist",
        "vcredist", "vc_redist", "dxsetup", "dotnet", "ubisoftconnect", "upc", "eac", "report", "updater", "helper",
    ];

    // carregam biblioteca de controle sem ser jogo (sites podem usar o controle). Nome exato: "opera" dentro de outro nome pode ser um jogo
    private static readonly HashSet<string> Programas = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "msedgewebview2", "firefox", "brave", "opera", "opera_gx", "vivaldi", "chromium", "arc", "zen",
        "librewolf", "waterfox", "thorium", "iexplore", "nvidia app", "nvidia overlay",
    };

    /// <summary>Recebe o nome do executável, sem pasta e sem ".exe".</summary>
    public static bool Conferir(string nome) =>
        Programas.Contains(nome) || Partes.Any(p => nome.Contains(p, StringComparison.OrdinalIgnoreCase));
}
