namespace WinControl.Services;

/// <summary>Uma combinação de teclado e a forma escrita dela, como "Ctrl+Alt+R".</summary>
public readonly record struct Teclas(bool Ctrl, bool Alt, bool Shift, bool Win, int Vk)
{
    private static readonly Dictionary<int, string> Nomes = new()
    {
        [0x20] = "Espaço", [0x0D] = "Enter", [0x08] = "Backspace", [0x2D] = "Insert", [0x2E] = "Delete",
        [0x24] = "Home", [0x23] = "End", [0x21] = "PageUp", [0x22] = "PageDown",
        [0x25] = "Esquerda", [0x26] = "Cima", [0x27] = "Direita", [0x28] = "Baixo",
        [0x60] = "Num0", [0x61] = "Num1", [0x62] = "Num2", [0x63] = "Num3", [0x64] = "Num4",
        [0x65] = "Num5", [0x66] = "Num6", [0x67] = "Num7", [0x68] = "Num8", [0x69] = "Num9",
    };

    public bool TemModificador => Ctrl || Alt || Shift || Win;

    /// <summary>Por que esta combinação não serve para um atalho, ou null se serve.</summary>
    public string? Problema()
    {
        if (!TemModificador) return "Use a tecla junto com Ctrl, Alt, Shift ou Win: sozinha, ela dispararia enquanto você digita.";
        bool digita = Vk is 0x20 or 0x0D or 0x08 or (>= '0' and <= '9') or (>= 'A' and <= 'Z') or (>= 0x60 and <= 0x6F) or (>= 0xBA and <= 0xE2);
        return Shift && !Ctrl && !Alt && !Win && digita ? "Shift com uma tecla de texto dispararia enquanto você digita. Junte Ctrl, Alt ou Win." : null;
    }

    /// <summary>Ctrl e uma letra, sem mais nada, quase sempre já faz algo no programa aberto, e continua fazendo.</summary>
    public bool ComumEmProgramas => Ctrl && !Alt && !Shift && !Win && Vk is >= 'A' and <= 'Z';

    /// <summary>Sem Ctrl, Alt, Shift ou Win, não vale: uma tecla sozinha dispararia ao digitar.</summary>
    public static Teclas? Ler(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;
        bool ctrl = false, alt = false, shift = false, win = false;
        int vk = 0;
        foreach (var parte in texto.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (parte.ToUpperInvariant())
            {
                case "CTRL": ctrl = true; break;
                case "ALT": alt = true; break;
                case "SHIFT": shift = true; break;
                case "WIN": win = true; break;
                default: vk = Codigo(parte); break;
            }
        }
        var t = new Teclas(ctrl, alt, shift, win, vk);
        return vk != 0 && t.TemModificador ? t : null;
    }

    private static int Codigo(string nome)
    {
        string n = nome.ToUpperInvariant();
        if (n.Length == 1 && n[0] is (>= 'A' and <= 'Z') or (>= '0' and <= '9')) return n[0];
        if (n[0] == 'F' && int.TryParse(n[1..], out int f) && f is >= 1 and <= 24) return 0x70 + f - 1;
        if (n.StartsWith("VK") && int.TryParse(n[2..], System.Globalization.NumberStyles.HexNumber, null, out int vk)) return vk;
        return Nomes.FirstOrDefault(x => x.Value.Equals(nome, StringComparison.OrdinalIgnoreCase)).Key;
    }

    public override string ToString()
    {
        var p = new List<string>();
        if (Win) p.Add("Win");
        if (Ctrl) p.Add("Ctrl");
        if (Alt) p.Add("Alt");
        if (Shift) p.Add("Shift");
        p.Add(Vk is (>= 'A' and <= 'Z') or (>= '0' and <= '9') ? ((char)Vk).ToString()
            : Vk is >= 0x70 and <= 0x87 ? $"F{Vk - 0x70 + 1}"
            : Nomes.TryGetValue(Vk, out var nome) ? nome : $"VK{Vk:X2}");
        return string.Join("+", p);
    }
}
