using System.Text.Json.Nodes;
using WinControl.Services;
using Xunit;

namespace WinControl.Tests;

public sealed class TeclasTests
{
    [Theory]
    [InlineData("Ctrl+Alt+R")]
    [InlineData("Win+Ctrl+Shift+D")]
    [InlineData("Ctrl+F5")]
    [InlineData("Alt+Espaço")]
    [InlineData("Ctrl+Alt+Cima")]
    [InlineData("Shift+Num5")]
    [InlineData("Ctrl+VKBA")]
    public void Vai_e_volta(string texto) => Assert.Equal(texto, Teclas.Ler(texto).ToString());

    [Theory]
    [InlineData("R")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+Inventada")]
    [InlineData("")]
    [InlineData(null)]
    public void Recusa(string? texto) => Assert.Null(Teclas.Ler(texto));

    [Theory]
    [InlineData("Shift+A", false)]
    [InlineData("Shift+Espaço", false)]
    [InlineData("Shift+F5", true)]
    [InlineData("Ctrl+Shift+A", true)]
    public void So_shift_com_tecla_de_texto_nao_serve(string texto, bool serve) => Assert.Equal(serve, Teclas.Ler(texto)!.Value.Problema() == null);

    [Theory]
    [InlineData("Aumentar o volume da música", "musica VOLUME", true)]
    [InlineData("Lâmpadas", "lampada", true)]
    [InlineData("TV: mudo", "tv volume", false)]
    [InlineData("Qualquer", " ", true)]
    public void Busca_ignora_acento_e_ordem(string texto, string procurado, bool acha) => Assert.Equal(acha, Busca.Combina(texto, procurado));
}

public sealed class AtalhosConfTests
{
    [Fact]
    public void Migra_mantendo_escolhas_e_o_que_estava_desligado()
    {
        var dados = new JsonObject { ["atalho_girar"] = "", ["atalho_painel"] = "Ctrl+Alt+P", ["agenda_ativa"] = true };
        Assert.True(AtalhosConf.Migrar(dados));
        Assert.Equal([new("Win+Ctrl+Shift+D", "tema"), new("Ctrl+Alt+P", "painel")], AtalhosConf.Ler(dados["atalhos"]));
        Assert.False(dados.ContainsKey("atalho_girar"));
        Assert.True(dados["agenda_ativa"]!.GetValue<bool>());
        Assert.False(AtalhosConf.Migrar(dados));     // da segunda vez não há o que fazer
    }

    [Fact]
    public void Nao_passa_por_cima_da_lista_nova()
    {
        var dados = new JsonObject { ["atalho_girar"] = "Ctrl+Alt+R", ["atalhos"] = new JsonArray() };
        Assert.True(AtalhosConf.Migrar(dados));
        Assert.Empty(AtalhosConf.Ler(dados["atalhos"]));
    }

    [Fact]
    public void Lista_estragada_nao_derruba()
    {
        Assert.Empty(AtalhosConf.Ler(JsonValue.Create("texto")));
        Assert.Single(AtalhosConf.Ler(JsonNode.Parse("""[1, {"teclas":"Ctrl+A"}, {"teclas":"Ctrl+B","acao":"tema"}]""")));
    }
}

public sealed class GestosTests
{
    private const byte Mute = 0x04;
    private const byte L1 = 0x01, R1 = 0x02, ShareOptions = 0x30;
    private readonly List<string> _vistos = [];
    private readonly Gestos _g;
    private DateTime _agora = new(2026, 1, 1);

    public GestosTests() => _g = new Gestos
    {
        AoReconhecer = _vistos.Add,
        AltTab = (primeiro, voltar) => _vistos.Add($"alttab {primeiro} {voltar}"),
        FimAltTab = () => _vistos.Add("fim"),
    };

    private void Passo(int ms, byte dpad = 8, byte face = 0, byte ombros = 0, byte b2 = 0)
    {
        _agora = _agora.AddMilliseconds(ms);
        var d = new byte[53];
        d[7] = (byte)(dpad | face);
        d[8] = ombros;
        d[9] = b2;
        _g.Processar(d, _agora);
    }

    [Theory]
    [InlineData(0, 0, "mute_cima")]
    [InlineData(2, 0, "mute_direita")]
    [InlineData(4, 0, "mute_baixo")]
    [InlineData(6, 0, "mute_esquerda")]
    [InlineData(8, 0x10, "mute_quadrado")]
    [InlineData(8, 0x20, "mute_x")]
    [InlineData(8, 0x40, "mute_circulo")]
    [InlineData(8, 0x80, "mute_triangulo")]
    public void Mute_com_botao_dispara_uma_vez(byte dpad, byte face, string esperado)
    {
        Passo(10, dpad, face);                  // sem o Mute não é gesto
        Passo(10);
        Passo(10, b2: Mute);
        Passo(10, dpad, face, b2: Mute);
        Passo(10, dpad, face, b2: Mute);        // segurar não repete
        Passo(10, b2: Mute);
        Passo(10);
        Assert.Equal([esperado], _vistos);
    }

    [Fact]
    public void Dois_toques_no_mute()
    {
        Passo(10, b2: Mute); Passo(50); Passo(200, b2: Mute); Passo(50);
        Assert.Equal(["mute_duplo"], _vistos);
    }

    [Fact]
    public void Toques_lentos_ou_depois_de_combinacao_nao_contam()
    {
        Passo(10, b2: Mute); Passo(50); Passo(600, b2: Mute); Passo(50);
        Passo(1000, b2: Mute); Passo(10, face: 0x40, b2: Mute); Passo(10); Passo(100, b2: Mute); Passo(10);
        Assert.Equal(["mute_circulo"], _vistos);
    }

    [Fact]
    public void Alt_tab_termina_ao_soltar_o_mute()
    {
        Passo(10, b2: Mute); Passo(10, ombros: R1, b2: Mute); Passo(10, b2: Mute); Passo(10, ombros: L1, b2: Mute); Passo(10);
        Assert.Equal(["alttab True False", "alttab False True", "fim"], _vistos);
    }

    [Fact]
    public void Controle_que_some_solta_o_alt_uma_vez()
    {
        Passo(10, b2: Mute); Passo(10, ombros: R1, b2: Mute);
        _g.Soltar(); _g.Soltar();
        Assert.Equal(["alttab True False", "fim"], _vistos);
    }

    [Fact]
    public void Share_options_distingue_toque_de_segurar()
    {
        Passo(10, ombros: ShareOptions); Passo(100);
        Passo(3000, ombros: ShareOptions); Passo(800, ombros: ShareOptions); Passo(500, ombros: ShareOptions); Passo(10);
        Assert.Equal(["share_options", "share_options_segurar"], _vistos);
    }

    [Fact]
    public void Share_options_repetido_logo_em_seguida_e_ignorado()
    {
        Passo(10, ombros: ShareOptions); Passo(100); Passo(300, ombros: ShareOptions); Passo(100);
        Assert.Equal(["share_options"], _vistos);
    }
}

public sealed class RokuXmlTests
{
    [Fact]
    public void Separa_apps_de_entradas()
    {
        var apps = RokuXml.Apps("""<apps><app id="tvinput.hdmi1" type="tvin" version="1">Fire TV</app><app id="12" type="appl" version="4">Netflix</app><app type="appl">Sem id</app></apps>""");
        Assert.Equal([new("tvinput.hdmi1", "Fire TV", true), new("12", "Netflix", false)], apps);
    }

    [Theory]
    [InlineData("ethernet", "AA:AA")]
    [InlineData("wifi", "BB:BB")]
    public void Usa_o_mac_da_placa_em_uso(string rede, string mac)
    {
        var i = RokuXml.Info($"<device-info><friendly-device-name>Sala</friendly-device-name><network-type>{rede}</network-type><ethernet-mac>AA:AA</ethernet-mac><wifi-mac>BB:BB</wifi-mac><power-mode>PowerOn</power-mode></device-info>");
        Assert.Equal(new InfoTv("Sala", mac, true), i);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<apps><app")]
    public void Resposta_ruim_vira_vazio(string? xml)
    {
        Assert.Empty(RokuXml.Apps(xml));
        Assert.Null(RokuXml.Info(xml));
    }
}

public sealed class NaoEhJogoTests
{
    [Theory]
    [InlineData("chrome", true)]
    [InlineData("MSEDGE", true)]
    [InlineData("firefox", true)]
    [InlineData("NVIDIA App", true)]
    [InlineData("NVIDIA Overlay", true)]
    [InlineData("UbisoftGameLauncher", true)]
    [InlineData("DarkSoulsRemastered", false)]
    [InlineData("ACOrigins", false)]
    [InlineData("P5R", false)]
    [InlineData("OperaFantasma", false)]
    [InlineData("Archipelago", false)]
    public void Separa_programas_de_jogos(string exe, bool ignora) => Assert.Equal(ignora, NaoEhJogo.Conferir(exe));
}

public sealed class EnderecoServidorTests
{
    [Theory]
    [InlineData("server.exemplo.com", "wss://server.exemplo.com/pc")]
    [InlineData(" https://server.exemplo.com/ ", "wss://server.exemplo.com/pc")]
    [InlineData("server.exemplo.com:8443", "wss://server.exemplo.com:8443/pc")]
    [InlineData("http://localhost:5080", "ws://localhost:5080/pc")]
    public void Aceita_o_nome_ou_o_endereco(string texto, string esperado) =>
        Assert.Equal(esperado, EnderecoServidor.Ler(texto, "/pc").uri?.ToString());

    [Theory]
    [InlineData("")]
    [InlineData("http://192.168.0.10:5080")]
    [InlineData("ftp://server.exemplo.com")]
    [InlineData("nome com espaço")]
    public void Recusa_o_que_nao_serve(string texto)
    {
        var (uri, erro) = EnderecoServidor.Ler(texto, "/pc");
        Assert.Null(uri);
        Assert.NotNull(erro);
    }

    [Fact]
    public void Espera_cresce_ate_um_minuto()
    {
        Assert.Equal(2, EnderecoServidor.Espera(0).TotalSeconds);
        Assert.Equal(60, EnderecoServidor.Espera(1000).TotalSeconds);
    }
}
