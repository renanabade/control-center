using System.Runtime.InteropServices;

namespace WinControl.Services;

/// <summary>
/// Atalhos globais, escolhidos nas configurações, numa thread própria. Usam um hook de teclado que não bloqueia a tecla:
/// outro programa (placa de vídeo, jogos) pode já ter registrado a mesma combinação, e o hook funciona mesmo assim.
/// </summary>
public static class Hotkeys
{
    private const int WhKeyboardLl = 13, WmKeyDown = 0x0100, WmSysKeyDown = 0x0104;
    private const int VkShift = 0x10, VkControl = 0x11, VkMenu = 0x12, VkLWin = 0x5B, VkRWin = 0x5C;

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg { public IntPtr hwnd; public uint message; public UIntPtr wParam; public IntPtr lParam; public uint time; public int x, y; }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")] private static extern int GetMessageW(out Msg m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookExW(int id, HookProc cb, IntPtr mod, uint thread);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);

    private static HookProc? _proc;      // referência fixa: o coletor de lixo não pode soltar o delegate
    private static volatile (Teclas teclas, string acao, bool repete)[] _atalhos = [];
    private static DateTime _ultimo = DateTime.MinValue;
    private static string _ultimaAcao = "";

    /// <summary>A tela está gravando um atalho novo: apertar a combinação atual não pode disparar a ação.</summary>
    public static volatile bool Pausado;

    /// <summary>Lê as escolhas de novo. Chamado sempre que o conforto.json muda, pela tela ou à mão.</summary>
    public static void Recarregar() => _atalhos = AtalhosConf.Ler(Conforto.Conf["atalhos"])
        .Select(i => (t: Teclas.Ler(i.Teclas), i.Acao)).Where(x => x.t != null)
        .Select(x => (x.t!.Value, x.Acao, Acoes.Buscar(x.Acao)?.Repete == true)).ToArray();

    /// <summary>Para mostrar no menu e nas dicas: " (Ctrl+Alt+R)", ou nada se a ação não tem atalho.</summary>
    public static string Sufixo(string acao) => _atalhos.FirstOrDefault(a => a.acao == acao) is { acao: not null } x ? $" ({x.teclas})" : "";

    // ---------------- hook ----------------
    private static bool Apertada(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static bool Bate(Teclas x, int vk) => x.Vk == vk
        && x.Ctrl == Apertada(VkControl) && x.Alt == Apertada(VkMenu) && x.Shift == Apertada(VkShift)
        && x.Win == (Apertada(VkLWin) || Apertada(VkRWin));

    private static IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && !Pausado && ((int)wParam == WmKeyDown || (int)wParam == WmSysKeyDown))
        {
            int vk = Marshal.ReadInt32(lParam);
            foreach (var a in _atalhos)
            {
                if (!Bate(a.teclas, vk)) continue;
                // segurar a tecla repete o aviso: vale um disparo só, menos no que é de repetir, como volume
                if (a.acao != _ultimaAcao || (DateTime.UtcNow - _ultimo).TotalMilliseconds > (a.repete ? 120 : 700))
                {
                    _ultimo = DateTime.UtcNow;
                    _ultimaAcao = a.acao;
                    Acoes.Executar(a.acao);
                }
                break;
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    public static void Start()
    {
        Recarregar();
        var thread = new Thread(() =>
        {
            _proc = OnKey;
            if (SetWindowsHookExW(WhKeyboardLl, _proc, GetModuleHandleW(null), 0) == IntPtr.Zero)
                Log.Write("Nao foi possivel instalar os atalhos de teclado");
            while (GetMessageW(out _, IntPtr.Zero, 0, 0) > 0) { }
        }) { IsBackground = true, Name = "atalhos" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
}
