using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinControl.Services;

/// <summary>
/// Modo desktop: fora de jogo, o DualSense comanda o Windows como mouse e teclado via SendInput.
/// Analógico esquerdo move o mouse (L2 deixa lento e preciso), direito rola a página.
/// ✕ clique esquerdo, □ clique direito, R3 clique do meio, ○ Esc, △ alterna teclado virtual,
/// R1 Enter, L1 Win, direcional = setas.
/// Com jogo aberto, Mute segurado ou modo desligado, solta tudo e fica quieto.
/// </summary>
internal sealed class DualSenseDesktop
{
    private const double VelMax = 1600.0;      // pixels por segundo no fim do analógico
    private const double RolagemMax = 18.0;    // entalhes de roda por segundo
    private const double ZonaMorta = 0.14;
    private const int WheelDelta = 120;

    private static readonly (byte grupo, byte mascara, ushort vk, bool mouse)[] Botoes =
    [
        // grupo: 0 = face (b0), 1 = ombros (b1), 2 = direcional
        (0, 0x20, 0, true),       // ✕ -> clique esquerdo (índice 0)
        (0, 0x10, 1, true),       // □ -> clique direito  (índice 1)
        (1, 0x80, 2, true),       // R3 -> clique do meio (índice 2)
        (0, 0x40, 0x1B, false),   // ○ -> Esc
        (1, 0x02, 0x0D, false),   // R1 -> Enter
        (1, 0x01, 0x5B, false),   // L1 -> Win esquerdo
        (2, 0x00, 0x26, false),   // ↑
        (2, 0x00, 0x28, false),   // ↓
        (2, 0x00, 0x25, false),   // ←
        (2, 0x00, 0x27, false),   // →
    ];

    private const byte Triangulo = 0x80;

    private long _ultimoTick;
    private readonly bool[] _segurados = new bool[Botoes.Length];
    private bool _triangulo;
    private double _rx, _ry, _sw, _sh;

    /// <summary>Trata um relatório do DualSense (span a partir do payload, mesmo formato do Reader).</summary>
    public void Processar(ReadOnlySpan<byte> d, bool ativo)
    {
        long agora = Stopwatch.GetTimestamp();
        double dt = _ultimoTick == 0 ? 0.0 : Math.Min((agora - _ultimoTick) / (double)Stopwatch.Frequency, 0.05);
        _ultimoTick = agora;

        if (!ativo)
        {
            SoltarTudo();
            return;
        }

        double lx = (d[0] - 127.5) / 127.5;
        double ly = (d[1] - 127.5) / 127.5;
        double rx = (d[2] - 127.5) / 127.5;
        double ry = (d[3] - 127.5) / 127.5;
        double l2 = d[4] / 255.0;
        int dpad = d[7] & 0x0F;
        byte b0 = (byte)(d[7] & 0xF0);
        byte b1 = d[8];

        var envios = new List<INPUT>(16);

        // movimento do mouse
        var (mx, my) = Curva(lx, ly, 2.2);
        double vel = VelMax * (1.0 - 0.75 * l2);
        _rx += mx * vel * dt;
        _ry += my * vel * dt;
        int dx = (int)Math.Truncate(_rx);
        int dy = (int)Math.Truncate(_ry);
        if (dx != 0 || dy != 0)
        {
            _rx -= dx;
            _ry -= dy;
            envios.Add(MouseMove(dx, dy));
        }

        // rolagem vertical e horizontal
        var (sx, sy) = Curva(rx, ry, 1.8);
        _sw += -sy * RolagemMax * WheelDelta * dt;
        _sh += sx * RolagemMax * WheelDelta * dt;
        int dw = (int)Math.Truncate(_sw);
        int dh = (int)Math.Truncate(_sh);
        if (dw != 0) { _sw -= dw; envios.Add(MouseWheel(dw, horizontal: false)); }
        if (dh != 0) { _sh -= dh; envios.Add(MouseWheel(dh, horizontal: true)); }
        if (sx == 0 && sy == 0) { _sw = 0; _sh = 0; }

        // botões e setas
        bool up = dpad is 7 or 0 or 1;
        bool right = dpad is 1 or 2 or 3;
        bool down = dpad is 3 or 4 or 5;
        bool left = dpad is 5 or 6 or 7;

        for (int i = 0; i < Botoes.Length; i++)
        {
            var (grupo, mascara, vk, mouse) = Botoes[i];
            bool apertado = grupo switch
            {
                0 => (b0 & mascara) != 0,
                1 => (b1 & mascara) != 0,
                _ => i switch { 6 => up, 7 => down, 8 => left, _ => right },
            };
            if (apertado != _segurados[i])
            {
                _segurados[i] = apertado;
                envios.Add(mouse ? MouseButton(vk, apertado) : KeyEvent(vk, apertado));
            }
        }

        // △ abre/fecha o teclado virtual do Windows
        bool tri = (b0 & Triangulo) != 0;
        if (tri && !_triangulo) AlternarTecladoVirtual();
        _triangulo = tri;

        if (envios.Count > 0) Enviar(envios);
    }

    public void SoltarTudo()
    {
        _rx = _ry = _sw = _sh = 0;
        _triangulo = false;
        var envios = new List<INPUT>();
        for (int i = 0; i < Botoes.Length; i++)
        {
            if (!_segurados[i]) continue;
            _segurados[i] = false;
            var (_, _, vk, mouse) = Botoes[i];
            envios.Add(mouse ? MouseButton(vk, false) : KeyEvent(vk, false));
        }
        if (envios.Count > 0) Enviar(envios);
    }

    private static (double, double) Curva(double x, double y, double expoente)
    {
        double m = Math.Sqrt(x * x + y * y);
        if (m < ZonaMorta) return (0, 0);
        double k = Math.Pow(Math.Min((m - ZonaMorta) / (1.0 - ZonaMorta), 1.0), expoente) / m;
        return (x * k, y * k);
    }

    private static void AlternarTecladoVirtual()
    {
        Task.Run(() =>
        {
            try
            {
                // Win + Ctrl + O alterna o Teclado Virtual (OSK) nativo do Windows; TabTip também funciona se instalado
                string tabTip = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "microsoft shared", "ink", "TabTip.exe");
                if (File.Exists(tabTip))
                {
                    Process.Start(new ProcessStartInfo(tabTip) { UseShellExecute = true });
                    return;
                }
                Process.Start(new ProcessStartInfo("osk.exe") { UseShellExecute = true });
            }
            catch (Exception e) { Log.Write($"modo desktop: teclado virtual falhou: {e.Message}"); }
        });
    }

    // ---------------- Win32 SendInput ----------------
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseEventMove = 0x0001;
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
    private const uint MouseEventRightDown = 0x0008;
    private const uint MouseEventRightUp = 0x0010;
    private const uint MouseEventMiddleDown = 0x0020;
    private const uint MouseEventMiddleUp = 0x0040;
    private const uint MouseEventWheel = 0x0800;
    private const uint MouseEventHWheel = 0x1000;
    private const uint KeyEventExtended = 0x0001;
    private const uint KeyEventKeyUp = 0x0002;

    private static INPUT MouseMove(int dx, int dy) => new()
    {
        type = InputMouse,
        u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, dwFlags = MouseEventMove } },
    };

    private static INPUT MouseWheel(int delta, bool horizontal) => new()
    {
        type = InputMouse,
        u = new InputUnion
        {
            mi = new MOUSEINPUT
            {
                mouseData = unchecked((uint)delta),
                dwFlags = horizontal ? MouseEventHWheel : MouseEventWheel,
            },
        },
    };

    private static INPUT MouseButton(ushort btn, bool down) => new()
    {
        type = InputMouse,
        u = new InputUnion
        {
            mi = new MOUSEINPUT
            {
                dwFlags = btn switch
                {
                    0 => down ? MouseEventLeftDown : MouseEventLeftUp,
                    1 => down ? MouseEventRightDown : MouseEventRightUp,
                    _ => down ? MouseEventMiddleDown : MouseEventMiddleUp,
                },
            },
        },
    };

    private static INPUT KeyEvent(ushort vk, bool down)
    {
        uint flags = down ? 0u : KeyEventKeyUp;
        if (vk is 0x25 or 0x26 or 0x27 or 0x28 or 0x5B) flags |= KeyEventExtended;
        return new INPUT
        {
            type = InputKeyboard,
            u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = flags } },
        };
    }

    private static void Enviar(List<INPUT> envios)
    {
        var arr = envios.ToArray();
        SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
    }

    // ---------------- Atalhos globais do controle (Alt+Tab) ----------------
    private const ushort VkMenu = 0x12;   // Alt
    private const ushort VkShift = 0x10;
    private const ushort VkTab = 0x09;

    public static void AltTabIniciar(bool voltar = false)
    {
        var seq = new List<INPUT>(4) { KeyEvent(VkMenu, true) };
        if (voltar) seq.Add(KeyEvent(VkShift, true));
        seq.Add(KeyEvent(VkTab, true));
        seq.Add(KeyEvent(VkTab, false));
        if (voltar) seq.Add(KeyEvent(VkShift, false));
        Enviar(seq);
    }

    public static void AltTabPasso(bool voltar = false)
    {
        var seq = new List<INPUT>(4);
        if (voltar) seq.Add(KeyEvent(VkShift, true));
        seq.Add(KeyEvent(VkTab, true));
        seq.Add(KeyEvent(VkTab, false));
        if (voltar) seq.Add(KeyEvent(VkShift, false));
        Enviar(seq);
    }

    public static void AltTabFinalizar() => Enviar([KeyEvent(VkMenu, false)]);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }
}
