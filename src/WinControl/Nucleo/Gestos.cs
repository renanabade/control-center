namespace WinControl.Services;

/// <summary>
/// Reconhece as combinações do DualSense nos relatórios dele, sem executar nada: quem usa decide o que cada gesto faz.
/// O Mute (botão do microfone) serve de "Shift". Mute + R1/L1 é sempre o Alt+Tab, porque precisa saber quando o Mute é solto.
/// </summary>
public sealed class Gestos
{
    public sealed record Gesto(string Id, string Nome, string Padrao);

    /// <summary>Na ordem em que aparecem nas configurações, com a ação de fábrica.</summary>
    public static readonly IReadOnlyList<Gesto> Todos =
    [
        new("mute_cima", "Mute + ↑", "controle.nativo"),
        new("mute_esquerda", "Mute + ←", "controle.xbox360"),
        new("mute_direita", "Mute + →", "controle.ps4"),
        new("mute_baixo", "Mute + ↓", "controle.automatico"),
        new("mute_triangulo", "Mute + △", "tv.janela"),
        new("mute_quadrado", "Mute + □", "console.alternar"),
        new("mute_circulo", "Mute + ○", ""),
        new("mute_x", "Mute + ✕", ""),
        new("mute_duplo", "Mute, dois toques", "audio.proxima"),
        new("share_options", "Share + Options, toque", "tv.alternar"),
        new("share_options_segurar", "Share + Options, segurar", "tv.so"),
    ];

    private static readonly TimeSpan EntreToques = TimeSpan.FromMilliseconds(450), Segurar = TimeSpan.FromMilliseconds(750),
                                     ToqueMinimo = TimeSpan.FromMilliseconds(40), Descanso = TimeSpan.FromSeconds(2);

    public Action<string> AoReconhecer { get; init; } = _ => { };
    /// <summary>Um passo do Alt+Tab: se é o primeiro, e se é para trás.</summary>
    public Action<bool, bool> AltTab { get; init; } = (_, _) => { };
    public Action FimAltTab { get; init; } = () => { };

    private int _dpad = 8;
    private byte _face, _ombros;
    private bool _mute, _usouCombo, _altTab, _segurou;
    private DateTime _ultimoToque = DateTime.MinValue, _ultimoShare = DateTime.MinValue;
    private DateTime? _inicioShare;

    /// <summary>Recebe os dados do relatório (a partir dos analógicos). Devolve true enquanto o Mute está apertado.</summary>
    public bool Processar(ReadOnlySpan<byte> d, DateTime agora)
    {
        int dpad = d[7] & 0x0F;
        byte face = (byte)(d[7] & 0xF0), ombros = (byte)(d[8] & 0x03);
        bool mute = (d[9] & 0x04) != 0, share = (d[8] & 0x30) == 0x30;

        if (mute)
        {
            _mute = true;
            if (dpad != 8) _usouCombo = true;
            if (dpad != _dpad)
                Avisar(dpad switch { 0 => "mute_cima", 2 => "mute_direita", 4 => "mute_baixo", 6 => "mute_esquerda", _ => null });
            int novos = face & ~_face;
            if ((novos & 0x10) != 0) Avisar("mute_quadrado");
            if ((novos & 0x20) != 0) Avisar("mute_x");
            if ((novos & 0x40) != 0) Avisar("mute_circulo");
            if ((novos & 0x80) != 0) Avisar("mute_triangulo");
            int ombrosNovos = ombros & ~_ombros;
            if ((ombrosNovos & 0x02) != 0) PassoAltTab(voltar: false);
            if ((ombrosNovos & 0x01) != 0) PassoAltTab(voltar: true);
        }
        else if (_mute)
        {
            bool combo = _usouCombo;
            _mute = _usouCombo = false;
            Soltar();
            if (!combo && agora - _ultimoToque <= EntreToques)
            {
                _ultimoToque = DateTime.MinValue;
                AoReconhecer("mute_duplo");
            }
            else _ultimoToque = combo ? DateTime.MinValue : agora;
        }

        if (share)
        {
            _inicioShare ??= agora;
            if (!_segurou && agora - _inicioShare >= Segurar)
            {
                _segurou = true;
                AvisarShare("share_options_segurar", agora);
            }
        }
        else if (_inicioShare is { } inicio)
        {
            if (!_segurou && agora - inicio >= ToqueMinimo) AvisarShare("share_options", agora);
            _inicioShare = null;
            _segurou = false;
        }

        (_dpad, _face, _ombros) = (dpad, face, ombros);
        return mute;
    }

    /// <summary>O controle sumiu no meio de um Alt+Tab: sem isto, o Alt ficaria preso.</summary>
    public void Soltar()
    {
        if (!_altTab) return;
        _altTab = false;
        FimAltTab();
    }

    private void Avisar(string? gesto)
    {
        if (gesto == null) return;
        _usouCombo = true;
        AoReconhecer(gesto);
    }

    private void PassoAltTab(bool voltar)
    {
        _usouCombo = true;
        AltTab(!_altTab, voltar);
        _altTab = true;
    }

    // trocar de tela leva um tempo: um segundo toque logo em seguida desfaria o primeiro
    private void AvisarShare(string gesto, DateTime agora)
    {
        if (agora - _ultimoShare < Descanso) return;
        _ultimoShare = agora;
        AoReconhecer(gesto);
    }
}
