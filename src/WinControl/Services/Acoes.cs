using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using WinControl.Pages;

namespace WinControl.Services;

/// <summary>
/// Algo que o app sabe fazer. A mesma ação serve de bloco no painel, atalho de teclado, gesto do DualSense ou item de menu.
/// </summary>
public sealed record Acao(string Id, string Nome, string Grupo, string Icone, Action Executar)
{
    /// <summary>Ligada agora? Nulo: não é de ligar e desligar, só de executar.</summary>
    public Func<bool>? Ativa { get; init; }
    /// <summary>O nome no bloco do painel, onde o estado logo abaixo já explica. Nas listas vale o nome inteiro.</summary>
    public string? Curto { get; init; }
    /// <summary>Uma linha com o estado, para o bloco do painel.</summary>
    public Func<string>? Estado { get; init; }
    /// <summary>A página do painel com os detalhes.</summary>
    public Type? Pagina { get; init; }
    public Func<bool>? Disponivel { get; init; }
    /// <summary>A aba das configurações que resolve quando ela não está disponível.</summary>
    public string? Aba { get; init; }
    /// <summary>Segurar o atalho repete (volume, brilho).</summary>
    public bool Repete { get; init; }

    public bool PodeUsar => Disponivel?.Invoke() ?? true;
}

/// <summary>Um programa, pasta ou site que o usuário cadastrou como comando.</summary>
public sealed record Comando(string Nome, string Alvo, string Argumentos);

/// <summary>O catálogo de tudo que dá para escolher. Cenas, saídas de som, apps da TV e comandos próprios entram sozinhos.</summary>
public static class Acoes
{
    public const string Luz = "Luz", Cenas = "Cenas", Telas = "Telas", Windows = "Windows", Tv = "TV", Console = "Jogos na TV",
                        Som = "Som", Controle = "Controle e periféricos", Meus = "Meus comandos";

    private static readonly List<Acao> Fixas = Montar();

    public static List<Acao> Todas()
    {
        var l = new List<Acao>(Fixas);
        foreach (var p in Conforto.Predefinicoes)
            l.Add(new("lampada.pre:" + p.Nome, $"Luz: {p.Nome} ({p.Brilho}%)", Luz, "\uEA80", () => Lamp.PresetOn(p.Brilho, p.Temperatura)) { Disponivel = TemLampada, Aba = "lampada" });
        foreach (var c in Conforto.Cenas.OfType<JsonObject>())
        {
            string nome = c["nome"]?.ToString() ?? "";
            if (nome.Length == 0) continue;
            l.Add(new("cena:" + nome, $"Cena {nome}", Cenas, Ui.SceneGlyph(nome), () => Conforto.ApplyScene(nome))
            {
                Ativa = () => Conforto.Cena == nome,
                Estado = () => Conforto.CenaPorNome(nome) is { } x ? Conforto.Describe(x) : "",
            });
        }
        foreach (var nome in AudioSel.ListarNomes())
            l.Add(new("audio:" + nome, $"Som em {nome}", Som, "\uE767", () =>
                {
                    if (!AudioSel.AtivarPorNome(nome)) Avisar("Som", $"{nome} não está disponível agora.");
                    Bus.Notify();
                })
                { Disponivel = () => AudioSel.Cfg.Ativo, Aba = "tv", Ativa = () => AudioSel.SaidaAtual() == nome });
        foreach (var a in RokuTv.Cfg.Apps.Where(a => !a.Entrada))
            l.Add(new("tv.app:" + a.Id, $"TV: abrir {a.Nome}", Tv, "\uE7F4", () => NaTv(() => RokuTv.AbrirApp(a.Id))) { Disponivel = TemTv, Aba = "tv" });
        foreach (var c in Comandos)
            l.Add(new("comando:" + c.Nome, c.Nome, Meus, "\uE756", () => Rodar(c)) { Estado = () => c.Alvo });
        return l;
    }

    public static Acao? Buscar(string? id) => string.IsNullOrEmpty(id) ? null : Fixas.FirstOrDefault(a => a.Id == id) ?? Todas().FirstOrDefault(a => a.Id == id);

    /// <summary>Fora da thread de quem chamou: várias ações falam com a rede ou trocam telas.</summary>
    public static Task Executar(string? id)
    {
        if (string.IsNullOrEmpty(id)) return Task.CompletedTask;
        return Task.Run(() =>
        {
            try
            {
                if (Buscar(id) is not { } a) { Avisar("Atalho", "Esta ação não existe mais. Escolha outra em Configurações → Atalhos."); return; }
                if (!a.PodeUsar) { Avisar(a.Nome, "Ainda não configurado ou não encontrado neste PC."); return; }
                a.Executar();
            }
            catch (Exception e)
            {
                Log.Write($"erro na ação {id}: {e}");
                Avisar("Control Center", $"Não consegui executar: {e.Message}");
            }
        });
    }

    /// <summary>O que tem nome escolhido pelo usuário (cena, saída de som, comando) mudou de nome: atalhos, gestos e blocos vão junto.</summary>
    public static void Renomear(string velho, string novo)
    {
        if (velho == novo) return;
        var atalhos = AtalhosConf.Ler(Conforto.Conf["atalhos"]);
        if (atalhos.Any(a => a.Acao == velho))
            Conforto.Definir("atalhos", AtalhosConf.Gravar(atalhos.Select(a => a.Acao == velho ? a with { Acao = novo } : a)));
        if (Painel.Contains(velho)) GravarPainel(Painel.Select(i => i == velho ? novo : i));
        foreach (var g in Gestos.Todos.Where(g => DualSense.AcaoDoGesto(g.Id) == velho)) DualSense.DefinirGesto(g.Id, novo);
    }

    // ---------------- comandos do usuário ----------------
    public static List<Comando> Comandos => (Conforto.Conf["comandos"] as JsonArray)?.OfType<JsonObject>()
        .Select(o => new Comando(o["nome"]?.ToString() ?? "", o["alvo"]?.ToString() ?? "", o["argumentos"]?.ToString() ?? ""))
        .Where(c => c.Nome.Length > 0 && c.Alvo.Length > 0).ToList() ?? [];

    public static void GravarComandos(IEnumerable<Comando> lista) => Conforto.Definir("comandos", new JsonArray(lista
        .Select(c => (JsonNode)new JsonObject { ["nome"] = c.Nome, ["alvo"] = c.Alvo, ["argumentos"] = c.Argumentos }).ToArray()));

    public static void Rodar(Comando c) =>
        Process.Start(new ProcessStartInfo(Environment.ExpandEnvironmentVariables(c.Alvo), c.Argumentos) { UseShellExecute = true });

    // ---------------- blocos do painel ----------------
    public static List<string> Painel => (Conforto.Conf["painel"] as JsonArray)?.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToList() ?? [];

    public static void GravarPainel(IEnumerable<string> ids) =>
        Conforto.Definir("painel", new JsonArray(ids.Distinct().Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()));

    // ---------------- apoio ----------------
    private static bool TemLampada() => Lamp.Aqui.Count > 0;
    private static bool TemTv() => RokuTv.Cfg.Ativo;

    private static void Avisar(string titulo, string texto) => Ui.Run(() => App.Tray?.Balloon(titulo, texto));

    private static void NaTv(Func<string?> acao)
    {
        if (acao() is { } erro) Avisar("TV", erro);
    }

    private static void NoConsole((bool ok, string desc) r)
    {
        if (!r.ok) Avisar("Jogos na TV", r.desc);
    }

    private static void Projetar(DisplayProjection.Mode m)
    {
        if (!DisplayProjection.Apply(m)) Avisar("Projetar", "O Windows não aplicou este modo. Há outra tela ligada no cabo?");
        Bus.Notify();
    }

    private static void BrilhoLuz(int passo)
    {
        if (Lamp.Cur is { On: true, Online: true } c) Core.SetLampBrightness(Math.Clamp(c.B + passo, 1, 100));
    }

    private static void BrilhoTelas(int passo)
    {
        if (Conforto.Flag("telas_juntas"))
        {
            if (Screens.Average() is { } media) Core.SetScreenBrightness(media + passo);
            return;
        }
        // cada tela anda a partir do brilho dela: a diferença entre elas foi escolhida
        foreach (var m in Screens.Monitors.Where(m => m.Ok && m.Value != null)) Core.SetScreenBrightness(m.Value!.Value + passo, m.Key);
    }

    private static void AbrirPagina(Type pagina) => Ui.Run(() =>
    {
        var p = App.OpenPanel();
        if (!p.IsShown) p.ShowNearTray();
        p.OpenPage(pagina);
    });

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    private static void Tecla(byte vk)
    {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 2, UIntPtr.Zero);
    }

    private static string LigadoOuNao(bool b) => b ? "Ligado" : "Desligado";

    private static List<Acao> Montar()
    {
        Acao DaTv(string id, string nome, string icone, Action fazer) => new(id, nome, Tv, icone, fazer) { Disponivel = TemTv, Aba = "tv" };
        // estas também mexem na tela da TV no Windows: sem saber qual é, não fariam nada
        Acao NaTela(string id, string nome, string icone, Action fazer) => DaTv(id, nome, icone, fazer) with { Disponivel = () => TemTv() && RokuTv.Cfg.Tela.Length > 0 };
        Acao TeclaTv(string id, string nome, string icone, string tecla) => DaTv(id, nome, icone, () => NaTv(() => RokuTv.Tecla(tecla)));
        Acao Emular(string id, DualSense.Modo m) => new(id, $"Emular {DualSense.Label(m)}", Controle, "\uE7FC", () => DualSense.SetModo(m)) { Ativa = () => DualSense.Efetivo == m };
        // sem TV configurada, abrem do mesmo jeito, na tela em uso
        Acao Jogo(string id, string nome, string icone, Action fazer, Func<bool>? ativa = null) => new(id, nome, Console, icone, fazer) { Ativa = ativa };

        return
        [
            new("lampada.alternar", "Ligar ou desligar as lâmpadas", Luz, "\uEA80", Lamp.TogglePower)
            {
                Curto = "Lâmpadas",
                Ativa = () => Lamp.Cur is { On: true, Online: true }, Estado = () => Ui.LampStatus(withTimer: false),
                Pagina = typeof(LampPage), Disponivel = TemLampada, Aba = "lampada",
            },
            new("lampada.mais", "Aumentar a luz", Luz, "\uE706", () => BrilhoLuz(10)) { Repete = true, Disponivel = TemLampada, Aba = "lampada" },
            new("lampada.menos", "Diminuir a luz", Luz, "\uEC8A", () => BrilhoLuz(-10)) { Repete = true, Disponivel = TemLampada, Aba = "lampada" },
            new("lampada.timer30", "Apagar a luz em 30 min", Luz, "\uE916", () => Lamp.SetTimer(30)) { Disponivel = TemLampada, Aba = "lampada" },

            new("telas", "Abrir a página das telas", Telas, "\uEBC6", () => AbrirPagina(typeof(ProjectPage)))
                { Curto = "Telas", Estado = () => DisplayProjection.Label(DisplayProjection.Current()), Pagina = typeof(ProjectPage) },
            new("telas.pc", "Só a tela do PC", Telas, "\uE7F8", () => Projetar(DisplayProjection.Mode.PcScreenOnly)) { Ativa = () => DisplayProjection.Current() == DisplayProjection.Mode.PcScreenOnly },
            new("telas.estender", "Estender as telas", Telas, "\uE8A9", () => Projetar(DisplayProjection.Mode.Extend)) { Ativa = () => DisplayProjection.Current() == DisplayProjection.Mode.Extend },
            new("telas.segunda", "Só a segunda tela", Telas, "\uE7F4", () => Projetar(DisplayProjection.Mode.SecondScreenOnly)) { Ativa = () => DisplayProjection.Current() == DisplayProjection.Mode.SecondScreenOnly },
            new("telas.mais", "Aumentar o brilho das telas", Telas, "\uE706", () => BrilhoTelas(10)) { Repete = true },
            new("telas.menos", "Diminuir o brilho das telas", Telas, "\uEC8A", () => BrilhoTelas(-10)) { Repete = true },
            new("telas.juntas", "Mudar o brilho de todas as telas juntas", Telas, "\uE71B", () => Core.ToggleOption("telas_juntas"))
                { Curto = "Brilho junto", Ativa = () => Conforto.Flag("telas_juntas"), Estado = () => Conforto.Flag("telas_juntas") ? "Todas as telas" : "Uma por vez" },
            new("tela.girar", "Girar monitor", Telas, "\uE7AD", () => App.Tray?.RotateNow()) { Disponivel = () => Conforto.Texto("monitor_girar").Length > 0 || Rotation.Listar().Count == 1, Aba = "aparelhos" },
            new("tela.alternar", "Ligar ou desligar uma tela", Telas, "\uE7F4", () => App.Tray?.ToggleScreenNow())
                { Disponivel = () => Conforto.Texto("tela_alternar").Length > 0, Aba = "aparelhos" },

            new("painel", "Abrir ou fechar o painel", Windows, "\uE8A0", () => Ui.Run(() => App.OpenPanel().TogglePanel())),
            new("configuracoes", "Abrir as configurações", Windows, "\uE713", () => Ui.Run(() => App.OpenSettings())),
            new("tema", "Trocar entre tema claro e escuro", Windows, "\uE708", () => Core.SetDark(!Theme.IsDark())) { Curto = "Tema escuro", Ativa = Theme.IsDark, Estado = () => LigadoOuNao(Theme.IsDark()) },
            new("luz_noturna", "Ligar ou desligar a Luz Noturna", Windows, "\uE793", () => { Theme.SetNightLight(!Theme.NightLightOn()); Bus.Notify(); })
                { Curto = "Luz Noturna", Ativa = Theme.NightLightOn, Estado = () => LigadoOuNao(Theme.NightLightOn()) },
            new("agenda", "Ligar ou pausar a agenda", Windows, "\uE787", () => Core.ToggleOption("agenda_ativa"))
            {
                Curto = "Agenda",
                Ativa = () => Conforto.Flag("agenda_ativa"), Aba = "cenas",
                Estado = () => !Conforto.Flag("agenda_ativa") ? "Desligada" : Conforto.NextItem() is { } n ? $"{n["hora"]} · {Conforto.Describe(n)}" : "Sem horários",
            },

            NaTela("tv.alternar", "Ligar ou desligar a TV no PC", "\uE7F4", () => RokuTv.Toggle()) with
            {
                Curto = "TV",
                Ativa = () => RokuTv.AtivaNoWindows, Pagina = typeof(TvPage),
                Estado = () => ModoConsole.Atual switch { "xbox" => "Xbox", "steam" => "Steam", _ => RokuTv.EmModoSoTv ? "Só TV" : RokuTv.AtivaNoWindows ? "Ligada no PC" : "Desligada" },
            },
            DaTv("tv.controle", "Controle remoto da TV", "\uE7F4", () => AbrirPagina(typeof(TvPage))),
            NaTela("tv.so", "Usar só a TV", "\uE7F4", () => RokuTv.SoTv(toggle: true)) with { Curto = "Só a TV", Ativa = () => RokuTv.EmModoSoTv, Estado = () => RokuTv.EmModoSoTv ? "As outras telas estão apagadas" : "Apaga as outras telas" },
            NaTela("tv.janela", "Mandar a janela para a TV", "\uE8A7", RokuTv.MoverJanelaAtivaParaTv),
            DaTv("tv.entrada_pc", "TV: ir para a entrada do PC", "\uE7F8", () => NaTv(() => RokuTv.AbrirApp(RokuTv.Cfg.HdmiPc))),
            DaTv("tv.entrada_outro", "TV: ir para a outra entrada", "\uE7F4", () => NaTv(() => RokuTv.AbrirApp(RokuTv.Cfg.HdmiOutro))),
            TeclaTv("tv.inicio", "TV: início", "\uE80F", "Home"),
            TeclaTv("tv.volume_mais", "TV: aumentar o volume", "\uE995", "VolumeUp") with { Repete = true },
            TeclaTv("tv.volume_menos", "TV: baixar o volume", "\uE993", "VolumeDown") with { Repete = true },
            TeclaTv("tv.mudo", "TV: mudo", "\uE74F", "VolumeMute"),
            TeclaTv("tv.pausar", "TV: tocar ou pausar", "\uE768", "Play"),

            Jogo("console.xbox", "Xbox na TV", "\uE7FC", () => NoConsole(ModoConsole.Abrir("xbox")), () => ModoConsole.Atual == "xbox"),
            Jogo("console.steam", "Steam na TV", "\uE7FC", () => NoConsole(ModoConsole.Abrir("steam")), () => ModoConsole.Atual == "steam"),
            Jogo("console.alternar", "Trocar entre Xbox e Steam", "\uE8AB", () => NoConsole(ModoConsole.Alternar())),
            Jogo("console.sair", "Sair do modo console", "\uE711", () => ModoConsole.Sair()),

            new("audio.proxima", "Próxima saída de som", Som, "\uE767", AudioSel.Ciclo)
                { Curto = "Saída de som", Disponivel = () => AudioSel.Cfg.Ativo, Aba = "tv", Estado = () => AudioSel.SaidaAtual() is { Length: > 0 } s ? s : "Trocar" },
            new("pc.volume_mais", "PC: aumentar o volume", Som, "\uE995", () => Tecla(0xAF)) { Repete = true },
            new("pc.volume_menos", "PC: baixar o volume", Som, "\uE993", () => Tecla(0xAE)) { Repete = true },
            new("pc.mudo", "PC: mudo", Som, "\uE74F", () => Tecla(0xAD)),
            new("pc.pausar", "PC: tocar ou pausar", Som, "\uE768", () => Tecla(0xB3)),
            new("pc.proxima", "PC: próxima faixa", Som, "\uE893", () => Tecla(0xB0)),

            new("controle", "Abrir a página do controle", Controle, "\uE7FC", () => AbrirPagina(typeof(DualSensePage)))
                { Curto = "Controle", Pagina = typeof(DualSensePage), Estado = () => !DualSense.Conectado ? "Desconectado" : DualSense.Label(DualSense.Efetivo) + (DualSense.Bateria is { } b ? $" · {b}%" : "") },
            Emular("controle.nativo", DualSense.Modo.DualSense),
            Emular("controle.xbox360", DualSense.Modo.Xbox360),
            Emular("controle.ps4", DualSense.Modo.Ps4),
            new("controle.automatico", "Emulação automática por jogo", Controle, "\uE7FC", () => DualSense.SetAutomatico(!DualSense.Cfg.Automatico)) { Ativa = () => DualSense.Cfg.Automatico },
            new("controle.desktop", "Usar o controle como mouse e teclado", Controle, "\uE962", () => DualSense.SetModoDesktop(!DualSense.Cfg.ModoDesktop))
                { Curto = "Controle mouse", Ativa = () => DualSense.Cfg.ModoDesktop, Estado = () => LigadoOuNao(DualSense.Cfg.ModoDesktop) },
            new("perifericos", "Abrir a página do mouse e teclado", Controle, "\uE765", () => AbrirPagina(typeof(PerifericosPage)))
                { Curto = "Mouse e teclado", Pagina = typeof(PerifericosPage), Disponivel = () => Perifericos.AlgumEncontrado, Estado = () => "Cor e brilho da luz" },
        ];
    }
}
