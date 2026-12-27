using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace WinControl.Services;

/// <summary>
/// Integração opcional com TV Roku na rede local (ECP, porta 8060), configurada em tv.json (desligada por padrão):
/// - Vigia a TV a cada 3 s: entrou no HDMI do PC -> liga a tela da TV no Windows; saiu/desligou -> desliga a tela
///   (evita telas fantasma em standby/boot/hotplug, com debounce de 3 leituras).
/// - Atalhos do DualSense (Share+Options): toggle (liga/desliga TV e tela) e só-TV (apaga/restaura as outras telas).
/// </summary>
public static class RokuTv
{
    public sealed class Config
    {
        public bool Ativo { get; set; }
        /// <summary>IP local da TV Roku (redescoberto via SSDP se mudar).</summary>
        public string Ip { get; set; } = "";
        /// <summary>Opcional: MAC da TV para Wake-on-LAN ao acordar.</summary>
        public string Mac { get; set; } = "";
        /// <summary>ID do EDID ou trecho do nome da tela da TV (como aparece em TelasLigadas).</summary>
        public string Tela { get; set; } = "";
        public string HdmiPc { get; set; } = "tvinput.hdmi2";
        public string HdmiOutro { get; set; } = "tvinput.hdmi1";
        /// <summary>Opcional: nome da saída de áudio (AudioSel) ao ligar o modo TV.</summary>
        public string AudioTv { get; set; } = "";
        public string Nome { get; set; } = "";
        /// <summary>Apps e entradas que a TV informou: guardados para dar nome aos atalhos com ela desligada.</summary>
        public List<AppTv> Apps { get; set; } = [];
    }

    public static Config Cfg { get; private set; } = new();

    private static string ConfigFile => Path.Combine(AppPaths.Dir, "tv.json");
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMilliseconds(1800) };
    private static readonly object AcaoGate = new();
    private static DateTime _acaoManualAte = DateTime.MinValue;
    private static List<string>? _telasAntesSoTv;

    private const int LeiturasParaSair = 3;
    private static readonly TimeSpan CooldownDesligar = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan IntervaloSsdp = TimeSpan.FromSeconds(45);

    public static void Start()
    {
        Load();
        IniciarVigia();
    }

    private static readonly object VigiaGate = new();
    private static bool _vigiando;
    /// <summary>Demonstração: a TV é de mentira, e o vigia não pode mexer nas telas de verdade.</summary>
    internal static bool SemVigia;

    private static void IniciarVigia()
    {
        lock (VigiaGate)
        {
            if (!Cfg.Ativo || _vigiando || SemVigia) return;
            _vigiando = true;
        }
        new Thread(VigiaLoop) { IsBackground = true, Name = "roku-tv" }.Start();
        Log.Write($"vigia Roku TV iniciado ({Cfg.Ip} / {Cfg.Tela})");
    }

    // ---------------- configuração pela tela ----------------
    /// <summary>Muda a configuração, grava e liga ou desliga o vigia conforme o caso.</summary>
    public static void Definir(Action<Config> mudar)
    {
        mudar(Cfg);
        Save();
        IniciarVigia();
        Bus.Notify();
    }

    /// <summary>
    /// Procura a TV na rede (ou usa o IP dado) e já preenche o que ela informa: nome, MAC, apps e entradas. Devolve o que
    /// deu errado, ou null. Bloqueia: chame fora da interface.
    /// </summary>
    public static string? Configurar(string? ip = null)
    {
        ip = string.IsNullOrWhiteSpace(ip) ? DescobrirSsdp() : ip.Trim();
        if (ip == null) return "Nenhuma TV Roku respondeu. Ela está ligada e na mesma rede que o PC? Você também pode digitar o IP.";
        if (!IPAddress.TryParse(ip, out _)) return $"\"{ip}\" não é um IP válido.";
        if (RokuXml.Info(GetTexto($"http://{ip}:8060/query/device-info")) is not { } info) return $"Nenhuma TV Roku respondeu em {ip}.";
        var apps = RokuXml.Apps(GetTexto($"http://{ip}:8060/query/apps"));
        Definir(c =>
        {
            c.Ip = ip;
            c.Nome = info.Nome;
            if (info.Mac.Length > 0) c.Mac = info.Mac;
            if (apps.Count > 0) c.Apps = apps;
            c.Ativo = true;
        });
        Log.Write($"TV: {info.Nome} em {ip}, {apps.Count} apps e entradas");
        return null;
    }

    // ---------------- controle remoto ----------------
    /// <summary>Aperta uma tecla do controle remoto (Home, Up, VolumeUp...). Devolve o que deu errado, ou null.</summary>
    public static string? Tecla(string tecla) => Mandar($"/keypress/{tecla}");

    public static string? AbrirApp(string id) => Mandar($"/launch/{Uri.EscapeDataString(id)}");

    public static Uri? IconeDoApp(string id) =>
        Uri.TryCreate($"http://{Cfg.Ip}:8060/query/icon/{Uri.EscapeDataString(id)}", UriKind.Absolute, out var u) ? u : null;

    private static string? Mandar(string caminho)
    {
        if (string.IsNullOrWhiteSpace(Cfg.Ip)) return "A TV ainda não foi configurada.";
        try
        {
            using var r = Http.PostAsync($"http://{Cfg.Ip}:8060{caminho}", null).GetAwaiter().GetResult();
            if (r.IsSuccessStatusCode) return null;
            Log.Write($"TV: {caminho} -> {(int)r.StatusCode}");
            return r.StatusCode == HttpStatusCode.Forbidden
                ? "A TV recusou. Nela, libere em Configurações → Sistema → Configurações avançadas → Controle por apps móveis."
                : $"A TV respondeu com erro {(int)r.StatusCode}.";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return "A TV não respondeu."; }
    }

    private static void Load()
    {
        try
        {
            if (File.Exists(ConfigFile))
                Cfg = JsonSerializer.Deserialize<Config>(File.ReadAllText(ConfigFile), Json) ?? new();
        }
        catch (Exception e) { Log.Write($"tv.json inválido, usando padrão: {e.Message}"); }
    }

    private static void Save()
    {
        try { File.WriteAllText(ConfigFile, JsonSerializer.Serialize(Cfg, Json)); }
        catch (Exception e) { Log.Write($"não consegui salvar tv.json: {e.Message}"); }
    }

    private static TelasLigadas.Tela? AcharTelaTv()
    {
        if (string.IsNullOrWhiteSpace(Cfg.Tela)) return null;
        return TelasLigadas.Listar().FirstOrDefault(t =>
            t.Id.Equals(Cfg.Tela, StringComparison.OrdinalIgnoreCase) ||
            t.Nome.Contains(Cfg.Tela, StringComparison.OrdinalIgnoreCase));
    }

    public static bool AtivaNoWindows => AcharTelaTv()?.Ligada == true;
    public static bool EmModoSoTv => _telasAntesSoTv != null && AtivaNoWindows;

    // ---------------- ações manuais (atalhos do controle) ----------------
    public static void Toggle(bool desligarTv = true)
    {
        if (!Cfg.Ativo) return;
        Task.Run(() =>
        {
            lock (AcaoGate)
            {
                _acaoManualAte = DateTime.UtcNow.AddSeconds(10);
                var tela = AcharTelaTv();
                if (tela?.Ligada == true) Desligar(desligarTv, soTela: false);
                else Ligar(soTela: false);
            }
        });
    }

    public static void SoTv(bool toggle = true)
    {
        if (!Cfg.Ativo) return;
        Task.Run(() =>
        {
            lock (AcaoGate)
            {
                _acaoManualAte = DateTime.UtcNow.AddSeconds(10);
                var telas = TelasLigadas.Listar();
                var tv = AcharTelaTv();
                if (tv == null) return;

                var outrasLigadas = telas.Where(t => t.Id != tv.Id && t.Ligada).ToList();
                if (toggle && tv.Ligada && outrasLigadas.Count == 0 && _telasAntesSoTv != null)
                {
                    // volta todas as telas que estavam ligadas antes do modo Só TV
                    foreach (var id in _telasAntesSoTv) TelasLigadas.Definir(id, true);
                    _telasAntesSoTv = null;
                    Ui.Run(() => App.Tray?.Balloon("TV", "Telas restauradas"));
                    Bus.Notify();
                    return;
                }

                GarantirSoTvLocked();
                Ui.Run(() => App.Tray?.Balloon("TV", "Modo Só TV"));
            }
        });
    }

    /// <summary>Garante que a TV esteja ligada e seja a única tela ativa (monitor principal).</summary>
    public static void GarantirSoTv()
    {
        if (!Cfg.Ativo) return;
        lock (AcaoGate)
        {
            _acaoManualAte = DateTime.UtcNow.AddSeconds(10);
            GarantirSoTvLocked();
        }
    }

    private static void GarantirSoTvLocked()
    {
        var telas = TelasLigadas.Listar();
        var tv = AcharTelaTv();
        if (tv == null) return;

        var outrasLigadas = telas.Where(t => t.Id != tv.Id && t.Ligada).ToList();
        // garante TV ligada antes de desligar as outras (nunca deixa o PC sem nenhuma tela)
        bool precisouLigar = !tv.Ligada;
        if (precisouLigar)
        {
            Ligar(soTela: false);
        }

        if (outrasLigadas.Count > 0)
        {
            _telasAntesSoTv = outrasLigadas.Select(t => t.Id).ToList();
            foreach (var outra in outrasLigadas) TelasLigadas.Definir(outra.Id, false);
        }
        Bus.Notify();

        // troca de entrada e áudio (Bluetooth SSH) rodam fora do lock para não travar a troca de telas
        if (!precisouLigar)
        {
            if (!string.IsNullOrWhiteSpace(Cfg.HdmiPc)) _ = Task.Run(() => PostEcp($"/launch/{Cfg.HdmiPc}"));
            if (!string.IsNullOrWhiteSpace(Cfg.AudioTv)) _ = Task.Run(() => AudioSel.AtivarPorNome(Cfg.AudioTv));
        }
    }

    /// <summary>Restaura as telas que foram desligadas ao entrar no modo Só TV.</summary>
    public static void RestaurarTelas()
    {
        lock (AcaoGate)
        {
            if (_telasAntesSoTv == null) return;
            foreach (var id in _telasAntesSoTv) TelasLigadas.Definir(id, true);
            _telasAntesSoTv = null;
            Bus.Notify();
        }
    }

    /// <summary>Controle síncrono de energia/modo da TV (usado pela API).</summary>
    public static void DefinirEnergia(bool ligar, bool soTv = false)
    {
        lock (AcaoGate)
        {
            _acaoManualAte = DateTime.UtcNow.AddSeconds(10);
            if (ligar && soTv) GarantirSoTvLocked();
            else if (ligar) Ligar(soTela: false);
            else Desligar(powerOff: true, soTela: false);
            Bus.Notify();
        }
    }

    private static bool Ligar(bool soTela)
    {
        if (!soTela)
        {
            EnviarWol(Cfg.Mac);
            PostEcp("/keypress/PowerOn");
            Thread.Sleep(600);
            if (!string.IsNullOrWhiteSpace(Cfg.HdmiPc)) PostEcp($"/launch/{Cfg.HdmiPc}");
        }
        bool ok = true;
        var tela = AcharTelaTv();
        if (tela != null && !tela.Ligada)
        {
            string desc;
            (ok, desc) = TelasLigadas.Definir(tela.Id, true);
            Log.Write($"TV: ligar tela -> {ok} ({desc})");
        }
        if (!soTela && !string.IsNullOrWhiteSpace(Cfg.AudioTv))
            _ = Task.Run(() => AudioSel.AtivarPorNome(Cfg.AudioTv));
        if (!soTela) Ui.Run(() => App.Tray?.Balloon("TV", "TV ligada no HDMI do PC"));
        return ok;
    }

    private static void Desligar(bool powerOff, bool soTela)
    {
        // se estava em Só TV, restaura as outras telas antes de desligar a TV
        if (_telasAntesSoTv != null)
        {
            foreach (var id in _telasAntesSoTv) TelasLigadas.Definir(id, true);
            _telasAntesSoTv = null;
        }
        var tela = AcharTelaTv();
        if (tela != null && tela.Ligada)
        {
            var (ok, desc) = TelasLigadas.Definir(tela.Id, false);
            Log.Write($"TV: desligar tela -> {ok} ({desc})");
        }
        if (!soTela)
        {
            if (powerOff) PostEcp("/keypress/PowerOff");
            else if (!string.IsNullOrWhiteSpace(Cfg.HdmiOutro)) PostEcp($"/launch/{Cfg.HdmiOutro}");
            _ = Task.Run(AudioSel.RestaurarAnterior);
            Ui.Run(() => App.Tray?.Balloon("TV", powerOff ? "TV desligada" : "TV fora do HDMI do PC"));
        }
    }

    // ---------------- vigia ECP (porta 8060) ----------------
    private enum Leitura { NoHdmiPc, Fora, Indefinida }

    private static void VigiaLoop()
    {
        bool? noHdmi = null;
        int foraSeguidas = 0;
        DateTime ultimoLigar = DateTime.MinValue;
        DateTime ultimoDesligar = DateTime.MinValue;
        DateTime ultimoSsdp = DateTime.MinValue;

        while (true)
        {
            lock (VigiaGate)
                if (!Cfg.Ativo) { _vigiando = false; return; }
            try
            {
                if (DateTime.UtcNow < _acaoManualAte)
                {
                    foraSeguidas = 0;
                    Thread.Sleep(1500);
                    continue;
                }

                var leitura = Consultar(ref ultimoSsdp);
                var tela = AcharTelaTv();
                bool telaAtiva = tela?.Ligada == true;

                if (leitura == Leitura.NoHdmiPc)
                {
                    foraSeguidas = 0;
                    ultimoDesligar = DateTime.MinValue;
                    if (noHdmi != true)
                    {
                        if (tela == null || telaAtiva)
                        {
                            noHdmi = true;
                        }
                        else if ((DateTime.UtcNow - ultimoLigar) >= TimeSpan.FromSeconds(10))
                        {
                            ultimoLigar = DateTime.UtcNow;
                            Log.Write("TV: entrou no HDMI do PC -> ligando tela");
                            bool ok;
                            lock (AcaoGate) ok = Ligar(soTela: true);
                            if (ok) noHdmi = true;
                        }
                    }
                }
                else if (leitura == Leitura.Fora)
                {
                    foraSeguidas++;
                    if (foraSeguidas >= LeiturasParaSair)
                    {
                        noHdmi = false;
                        if (telaAtiva && (DateTime.UtcNow - ultimoDesligar) >= CooldownDesligar)
                        {
                            ultimoDesligar = DateTime.UtcNow;
                            Log.Write("TV: fora do HDMI do PC com tela ativa -> desligando tela");
                            lock (AcaoGate) Desligar(powerOff: false, soTela: true);
                        }
                    }
                }
            }
            catch (Exception e) { Log.Write($"TV: erro no vigia: {e.Message}"); }
            Thread.Sleep(3000);
        }
    }

    private static Leitura Consultar(ref DateTime ultimoSsdp)
    {
        string ip = Cfg.Ip;
        string? dev = string.IsNullOrWhiteSpace(ip) ? null : GetTexto($"http://{ip}:8060/query/device-info");
        if (dev == null)
        {
            if ((DateTime.UtcNow - ultimoSsdp) < IntervaloSsdp) return Leitura.Fora;
            ultimoSsdp = DateTime.UtcNow;
            var novoIp = DescobrirSsdp();
            if (novoIp == null) return Leitura.Fora;
            dev = GetTexto($"http://{novoIp}:8060/query/device-info");
            if (dev == null) return Leitura.Fora;
            if (novoIp != ip)
            {
                Log.Write($"TV: Roku redescoberta em {novoIp} (antes {ip})");
                Cfg.Ip = novoIp;
                Save();
            }
            ip = novoIp;
        }

        if (!dev.Contains("<power-mode>PowerOn</power-mode>", StringComparison.Ordinal))
            return Leitura.Fora;

        var app = GetTexto($"http://{ip}:8060/query/active-app");
        if (app == null) return Leitura.Fora;
        if (app.Contains($"id=\"{Cfg.HdmiPc}\"", StringComparison.Ordinal))
            return Leitura.NoHdmiPc;

        // resposta vazia/incompleta no meio do uso não conta para desligar a tela
        bool temId = app.Contains("id=\"", StringComparison.Ordinal) && !app.Contains("id=\"\"", StringComparison.Ordinal);
        bool temApp = app.Contains("</app>", StringComparison.Ordinal);
        return (temId || temApp) ? Leitura.Fora : Leitura.Indefinida;
    }

    private static string? GetTexto(string url)
    {
        try { return Http.GetStringAsync(url).GetAwaiter().GetResult(); }
        catch { return null; }
    }

    private static void PostEcp(string path)
    {
        if (string.IsNullOrWhiteSpace(Cfg.Ip)) return;
        try { Http.PostAsync($"http://{Cfg.Ip}:8060{path}", null).GetAwaiter().GetResult(); }
        catch { }
    }

    private static string? DescobrirSsdp()
    {
        try
        {
            byte[] msg = Encoding.ASCII.GetBytes(
                "M-SEARCH * HTTP/1.1\r\nHost: 239.255.255.250:1900\r\nMan: \"ssdp:discover\"\r\nST: roku:ecp\r\nMX: 2\r\n\r\n");
            using var udp = new UdpClient();
            udp.Client.ReceiveTimeout = 1800;
            udp.Send(msg, msg.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
            var end = DateTime.UtcNow.AddMilliseconds(1800);
            while (DateTime.UtcNow < end)
            {
                var ep = new IPEndPoint(IPAddress.Any, 0);
                var data = udp.Receive(ref ep);
                string txt = Encoding.ASCII.GetString(data);
                if (!txt.Contains("roku", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var linha in txt.Split('\n'))
                {
                    if (!linha.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase)) continue;
                    string val = linha["LOCATION:".Length..].Trim();
                    if (Uri.TryCreate(val, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
                        return uri.Host;
                }
                return ep.Address.ToString();
            }
        }
        catch { }
        return null;
    }

    private static void EnviarWol(string mac)
    {
        if (string.IsNullOrWhiteSpace(mac)) return;
        try
        {
            var hex = mac.Replace(":", "").Replace("-", "").Trim();
            if (hex.Length != 12) return;
            var macBytes = Convert.FromHexString(hex);
            var pkt = new byte[6 + 16 * 6];
            Array.Fill<byte>(pkt, 0xFF, 0, 6);
            for (int i = 0; i < 16; i++) Array.Copy(macBytes, 0, pkt, 6 + i * 6, 6);
            using var udp = new UdpClient { EnableBroadcast = true };
            udp.Send(pkt, pkt.Length, new IPEndPoint(IPAddress.Broadcast, 9));
        }
        catch { }
    }

    // ---------------- mover janela ativa para a TV ----------------
    public static void MoverJanelaAtivaParaTv()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return;

            var cls = new StringBuilder(64);
            GetClassNameW(hwnd, cls, cls.Capacity);
            string classe = cls.ToString();
            if (classe is "Shell_TrayWnd" or "SecondaryTrayWnd" or "Progman" or "WorkerW")
            {
                Log.Write($"TV: ignorando janela do shell ({classe})");
                return;
            }

            if (!TentarObterRetanguloTv(out var tvMon, out var tvWork))
            {
                Log.Write("TV: monitor da TV não está ativo para mover janela");
                Ui.Run(() => App.Tray?.Balloon("TV", "Ligue a TV antes de puxar a janela"));
                return;
            }

            bool minimizada = IsIconic(hwnd);
            bool maximizada = IsZoomed(hwnd);
            if (minimizada)
            {
                ShowWindow(hwnd, SwRestore);
                Thread.Sleep(50);
            }

            GetWindowRect(hwnd, out var wr);
            int curW = wr.Right - wr.Left;
            int curH = wr.Bottom - wr.Top;

            var hMonCur = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            bool semBordasCheia = false;
            if (hMonCur != IntPtr.Zero)
            {
                var miCur = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfoW(hMonCur, ref miCur))
                {
                    int monW = miCur.rcMonitor.Right - miCur.rcMonitor.Left;
                    int monH = miCur.rcMonitor.Bottom - miCur.rcMonitor.Top;
                    semBordasCheia = !maximizada && curW >= monW - 4 && curH >= monH - 4;
                }
            }

            if (maximizada) ShowWindow(hwnd, SwRestore);

            if (semBordasCheia)
            {
                int w = tvMon.Right - tvMon.Left;
                int h = tvMon.Bottom - tvMon.Top;
                SetWindowPos(hwnd, IntPtr.Zero, tvMon.Left, tvMon.Top, w, h, SwpNoZOrder | SwpShowWindow);
            }
            else
            {
                int workW = tvWork.Right - tvWork.Left;
                int workH = tvWork.Bottom - tvWork.Top;
                int w = curW > 0 ? Math.Min(curW, workW) : workW;
                int h = curH > 0 ? Math.Min(curH, workH) : workH;
                int x = tvWork.Left + Math.Max(0, (workW - w) / 2);
                int y = tvWork.Top + Math.Max(0, (workH - h) / 2);
                SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, SwpNoZOrder | SwpShowWindow);
                if (maximizada) ShowWindow(hwnd, SwMaximize);
            }

            SetForegroundWindow(hwnd);
            Log.Write("TV: janela movida para a TV");
            Ui.Run(() => App.Tray?.Balloon("TV", "Janela movida para a TV"));
        }
        catch (Exception e)
        {
            Log.Write($"TV: erro ao mover janela para a TV: {e.Message}");
        }
    }

    private static bool TentarObterRetanguloTv(out RECT tvMon, out RECT tvWork)
    {
        tvMon = default;
        tvWork = default;
        string? gdiName = ObterGdiNameDaTv();
        var monitores = new List<(string dev, RECT mon, RECT work)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfoW(hMon, ref mi))
                monitores.Add((mi.szDevice, mi.rcMonitor, mi.rcWork));
            return true;
        }, IntPtr.Zero);

        if (monitores.Count == 0) return false;
        if (!string.IsNullOrEmpty(gdiName))
        {
            var achado = monitores.FirstOrDefault(m => string.Equals(m.dev, gdiName, StringComparison.OrdinalIgnoreCase));
            if (achado.dev != null)
            {
                tvMon = achado.mon;
                tvWork = achado.work;
                return true;
            }
        }
        if (monitores.Count == 1)
        {
            tvMon = monitores[0].mon;
            tvWork = monitores[0].work;
            return true;
        }
        return false;
    }

    private static string? ObterGdiNameDaTv()
    {
        if (string.IsNullOrWhiteSpace(Cfg.Tela)) return null;
        if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out uint np, out uint nm) != 0) return null;
        IntPtr paths = Marshal.AllocHGlobal((int)Math.Max(1, np) * 72);
        IntPtr modes = Marshal.AllocHGlobal((int)Math.Max(1, nm) * 64);
        try
        {
            if (QueryDisplayConfig(QdcOnlyActivePaths, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return null;
            for (int i = 0; i < np; i++)
            {
                var (caminho, nome) = Rotation.TargetDevice(paths, i);
                string id = Rotation.IdDoEdid(caminho);
                bool bate = id.Equals(Cfg.Tela, StringComparison.OrdinalIgnoreCase) ||
                            nome.Contains(Cfg.Tela, StringComparison.OrdinalIgnoreCase);
                if (!bate) continue;

                var src = new DisplayConfigSourceDeviceName
                {
                    type = 1,
                    size = Marshal.SizeOf<DisplayConfigSourceDeviceName>(),
                    adapterId = Marshal.ReadInt64(paths, i * 72),
                    id = (uint)Marshal.ReadInt32(paths, i * 72 + 8),
                };
                IntPtr pSrc = Marshal.AllocHGlobal(src.size);
                try
                {
                    Marshal.StructureToPtr(src, pSrc, false);
                    if (DisplayConfigGetDeviceInfo(pSrc) == 0)
                    {
                        src = Marshal.PtrToStructure<DisplayConfigSourceDeviceName>(pSrc);
                        return src.viewGdiDeviceName;
                    }
                }
                finally { Marshal.FreeHGlobal(pSrc); }
            }
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(paths);
            Marshal.FreeHGlobal(modes);
        }
    }

    private const uint QdcOnlyActivePaths = 2;
    private const int SwRestore = 9, SwMaximize = 3;
    private const uint SwpNoZOrder = 0x0004, SwpShowWindow = 0x0040;
    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayConfigSourceDeviceName
    {
        public int type;
        public int size;
        public long adapterId;
        public uint id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEX lpmi);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);
    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint f, out uint np, out uint nm);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint f, ref uint np, IntPtr paths, ref uint nm, IntPtr modes, IntPtr topo);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(IntPtr req);
}
