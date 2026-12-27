using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WinControl.Services;

/// <summary>
/// Alternador de saída de som (configurável em audio.json, desligado por padrão).
/// Pode rodar um comando externo ou ciclar entre dispositivos de áudio do Windows,
/// incluindo handoff de caixa Bluetooth compartilhada com outro host via SSH (ex.: Echo Dot no servidor).
/// </summary>
public static class AudioSel
{
    public sealed class Saida
    {
        /// <summary>Nome amigável mostrado na notificação.</summary>
        public string Nome { get; set; } = "";
        /// <summary>Trecho do nome do dispositivo de reprodução no Windows (case-insensitive).</summary>
        public string MatchNome { get; set; } = "";
        /// <summary>Opcional: host SSH (ex.: "srv") que precisa soltar/reconectar este dispositivo Bluetooth.</summary>
        public string SshHost { get; set; } = "";
        /// <summary>Opcional: adaptador Bluetooth no host SSH (MAC).</summary>
        public string SshAdaptadorBt { get; set; } = "";
        /// <summary>Opcional: endereço MAC Bluetooth do dispositivo (para handoff via SSH).</summary>
        public string MacBluetooth { get; set; } = "";
    }

    public sealed class Config
    {
        public bool Ativo { get; set; }
        /// <summary>Opcional: comando externo para executar no ciclo (substitui a lista interna).</summary>
        public string Comando { get; set; } = "";
        public List<Saida> Saidas { get; set; } = [];
    }

    public static Config Cfg { get; private set; } = new();

    private static string ConfigFile => Path.Combine(AppPaths.Dir, "audio.json");
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static readonly object Gate = new();
    private static int _indice = -1;
    private static string? _anteriorId;

    public static void Load()
    {
        try
        {
            if (File.Exists(ConfigFile))
                Cfg = JsonSerializer.Deserialize<Config>(File.ReadAllText(ConfigFile), Json) ?? new();
        }
        catch (Exception e) { Log.Write($"audio.json inválido, usando padrão: {e.Message}"); }
    }

    /// <summary>Muda a configuração e grava. A posição do ciclo recomeça, porque a lista pode ter mudado.</summary>
    public static void Definir(Action<Config> mudar)
    {
        // sem o Gate: uma troca por Bluetooth o segura por segundos, e isto roda na interface. Por isso a lista é trocada inteira
        Cfg.Saidas = [.. Cfg.Saidas];
        mudar(Cfg);
        _indice = -1;
        try { File.WriteAllText(ConfigFile, JsonSerializer.Serialize(Cfg, Json)); }
        catch (Exception e) { Log.Write($"não consegui salvar audio.json: {e.Message}"); }
        Bus.Notify();
    }

    /// <summary>As saídas de som que o Windows vê agora, pelo nome dele.</summary>
    public static List<string> Dispositivos() => ListarAtivos().Select(d => d.nome).Where(n => n.Length > 0).Distinct().ToList();

    public static IReadOnlyList<string> ListarNomes() => Cfg.Saidas.Select(s => s.Nome).ToList();

    public static string? SaidaAtual()
    {
        try
        {
            var id = ObterPadraoId();
            if (id == null) return null;
            var dev = ListarAtivos().FirstOrDefault(d => d.id == id);
            if (string.IsNullOrWhiteSpace(dev.nome)) return null;
            var configurada = Cfg.Saidas.FirstOrDefault(s =>
                !string.IsNullOrWhiteSpace(s.MatchNome) &&
                dev.nome.Contains(s.MatchNome, StringComparison.OrdinalIgnoreCase));
            return configurada?.Nome ?? dev.nome;
        }
        catch { return null; }
    }

    /// <summary>Avança para a próxima saída de som configurada e disponível no Windows.</summary>
    public static void Ciclo()
    {
        if (!Cfg.Ativo) return;
        Task.Run(() =>
        {
            lock (Gate)
            {
                var saidas = Cfg.Saidas;
                if (!string.IsNullOrWhiteSpace(Cfg.Comando))
                {
                    ExecutarExterno(Cfg.Comando);
                    return;
                }
                if (saidas.Count == 0) return;

                var atual = ObterPadraoId();
                var dispositivos = ListarAtivos();
                if (_indice < 0 && atual != null)
                {
                    var nomeAtual = dispositivos.FirstOrDefault(d => d.id == atual).nome ?? "";
                    _indice = saidas.FindIndex(s => !string.IsNullOrWhiteSpace(s.MatchNome) &&
                        nomeAtual.Contains(s.MatchNome, StringComparison.OrdinalIgnoreCase));
                }

                var saidaAnterior = _indice >= 0 && _indice < saidas.Count ? saidas[_indice] : null;
                for (int passo = 1; passo <= saidas.Count; passo++)
                {
                    int idx = (_indice + passo + saidas.Count) % saidas.Count;
                    var alvo = saidas[idx];
                    if (TentarAtivar(alvo, saidaAnterior))
                    {
                        _indice = idx;
                        return;
                    }
                }
                Log.Write("audio-sel: nenhuma das saídas configuradas está disponível");
            }
        });
    }

    /// <summary>Ativa uma saída específica pelo nome ou MatchNome (usado pelo modo TV).</summary>
    public static bool AtivarPorNome(string nome)
    {
        if (!Cfg.Ativo || string.IsNullOrWhiteSpace(nome)) return false;
        lock (Gate)
        {
            var saidas = Cfg.Saidas;
            var alvo = saidas.FirstOrDefault(s =>
                s.Nome.Equals(nome, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(s.MatchNome) && s.MatchNome.Contains(nome, StringComparison.OrdinalIgnoreCase)));
            if (alvo == null) return false;
            _anteriorId = ObterPadraoId();
            var anterior = _indice >= 0 && _indice < saidas.Count ? saidas[_indice] : null;
            if (!TentarAtivar(alvo, anterior)) return false;
            _indice = saidas.IndexOf(alvo);
            return true;
        }
    }

    /// <summary>Restaura a saída anterior (antes de AtivarPorNome) e devolve eventual Bluetooth ao servidor SSH.</summary>
    public static void RestaurarAnterior()
    {
        if (!Cfg.Ativo) return;
        lock (Gate)
        {
            var saidas = Cfg.Saidas;
            var atual = _indice >= 0 && _indice < saidas.Count ? saidas[_indice] : null;
            if (!string.IsNullOrWhiteSpace(_anteriorId))
            {
                DefinirPadrao(_anteriorId);
                _anteriorId = null;
            }
            if (atual != null && !string.IsNullOrWhiteSpace(atual.SshHost) && !string.IsNullOrWhiteSpace(atual.MacBluetooth))
                SshBt(atual, "connect");
        }
    }

    private static bool TentarAtivar(Saida alvo, Saida? anterior)
    {
        if (string.IsNullOrWhiteSpace(alvo.MatchNome)) return false;

        // se o alvo pertence a um servidor SSH, pede para soltar lá antes de tentar no Windows
        bool temHandoff = !string.IsNullOrWhiteSpace(alvo.SshHost) && !string.IsNullOrWhiteSpace(alvo.MacBluetooth);
        if (temHandoff)
        {
            Ui.Run(() => App.Tray?.Balloon("Som", $"Conectando {alvo.Nome}…"));
            SshBt(alvo, "disconnect");
            Thread.Sleep(2000);
        }

        // procura dispositivo ativo no Windows (com pequenas tentativas se acabou de soltar do servidor)
        int tentativas = temHandoff ? 4 : 1;
        for (int t = 0; t < tentativas; t++)
        {
            var dev = ListarAtivos().FirstOrDefault(d => d.nome.Contains(alvo.MatchNome, StringComparison.OrdinalIgnoreCase));
            if (dev.id != null)
            {
                if (DefinirPadrao(dev.id))
                {
                    string label = string.IsNullOrWhiteSpace(alvo.Nome) ? dev.nome : alvo.Nome;
                    Log.Write($"audio-sel: saída -> {label}");
                    Ui.Run(() => App.Tray?.Balloon("Saída de som", label));
                    if (anterior != null && anterior != alvo &&
                        !string.IsNullOrWhiteSpace(anterior.SshHost) && !string.IsNullOrWhiteSpace(anterior.MacBluetooth))
                    {
                        Task.Run(() => SshBt(anterior, "connect"));
                    }
                    return true;
                }
            }
            if (t + 1 < tentativas) Thread.Sleep(1500);
        }
        return false;
    }

    private static void SshBt(Saida s, string acao)
    {
        try
        {
            string sel = string.IsNullOrWhiteSpace(s.SshAdaptadorBt) ? "" : $"select {s.SshAdaptadorBt}\\n";
            int espera = acao == "disconnect" ? 2 : 6;
            string remoto = $"(printf '{sel}{acao} {s.MacBluetooth}\\n'; sleep {espera}) | timeout 15 bluetoothctl >/dev/null 2>&1";
            var psi = new ProcessStartInfo("ssh")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("BatchMode=yes");
            psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("ConnectTimeout=5");
            psi.ArgumentList.Add(s.SshHost);
            psi.ArgumentList.Add(remoto);
            using var p = Process.Start(psi);
            p?.WaitForExit(30_000);
        }
        catch (Exception e) { Log.Write($"audio-sel: ssh {s.SshHost} falhou: {e.Message}"); }
    }

    private static void ExecutarExterno(string cmd)
    {
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c {cmd}") { CreateNoWindow = true, UseShellExecute = false });
        }
        catch (Exception e) { Log.Write($"audio-sel: erro ao rodar comando externo: {e.Message}"); }
    }

    // ---------------- CoreAudio COM (sem dependências externas) ----------------
    private static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid ClsidPolicyConfig = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    private static readonly PropertyKey PkeyDeviceFriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
    private const int ERender = 0;
    private const int DeviceStateActive = 0x00000001;

    private static string? ObterPadraoId()
    {
        IMMDeviceEnumerator? en = null;
        IMMDevice? dev = null;
        try
        {
            en = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator)!)!;
            if (en.GetDefaultAudioEndpoint(ERender, 0, out dev) != 0 || dev == null) return null;
            dev.GetId(out var id);
            return id;
        }
        catch { return null; }
        finally
        {
            if (dev != null) Marshal.ReleaseComObject(dev);
            if (en != null) Marshal.ReleaseComObject(en);
        }
    }

    private static List<(string? id, string nome)> ListarAtivos()
    {
        var lista = new List<(string? id, string nome)>();
        IMMDeviceEnumerator? en = null;
        IMMDeviceCollection? col = null;
        try
        {
            en = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator)!)!;
            if (en.EnumAudioEndpoints(ERender, DeviceStateActive, out col) != 0 || col == null) return lista;
            col.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? dev = null;
                IPropertyStore? store = null;
                try
                {
                    if (col.Item(i, out dev) != 0 || dev == null) continue;
                    dev.GetId(out var id);
                    if (dev.OpenPropertyStore(0, out store) != 0 || store == null) continue;
                    var key = PkeyDeviceFriendlyName;
                    store.GetValue(ref key, out var pv);
                    string nome = pv.vt == 31 && pv.ptr != IntPtr.Zero ? Marshal.PtrToStringUni(pv.ptr) ?? "" : "";
                    PropVariantClear(ref pv);
                    if (!string.IsNullOrEmpty(id)) lista.Add((id, nome));
                }
                finally
                {
                    if (store != null) Marshal.ReleaseComObject(store);
                    if (dev != null) Marshal.ReleaseComObject(dev);
                }
            }
        }
        catch (Exception e) { Log.Write($"audio-sel: erro ao listar saídas: {e.Message}"); }
        finally
        {
            if (col != null) Marshal.ReleaseComObject(col);
            if (en != null) Marshal.ReleaseComObject(en);
        }
        return lista;
    }

    private static bool DefinirPadrao(string deviceId)
    {
        IPolicyConfig? cfg = null;
        try
        {
            cfg = (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidPolicyConfig)!)!;
            // 0 = Console, 1 = Multimedia, 2 = Communications
            cfg.SetDefaultEndpoint(deviceId, 0);
            cfg.SetDefaultEndpoint(deviceId, 1);
            cfg.SetDefaultEndpoint(deviceId, 2);
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"audio-sel: erro ao trocar saída padrão: {e.Message}");
            return false;
        }
        finally
        {
            if (cfg != null) Marshal.ReleaseComObject(cfg);
        }
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort vt;
        public ushort r1, r2, r3;
        public IntPtr ptr;
        public IntPtr ptr2;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IMMDeviceCollection ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint pcDevices);
        [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(int stgmAccess, out IPropertyStore ppProperties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PropertyKey pkey);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant pv);
    }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(string a, IntPtr b);
        [PreserveSig] int GetDeviceFormat(string a, int b, IntPtr c);
        [PreserveSig] int ResetDeviceFormat(string a);
        [PreserveSig] int SetDeviceFormat(string a, IntPtr b, IntPtr c);
        [PreserveSig] int GetProcessingPeriod(string a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetProcessingPeriod(string a, IntPtr b);
        [PreserveSig] int GetShareMode(string a, IntPtr b);
        [PreserveSig] int SetShareMode(string a, IntPtr b);
        [PreserveSig] int GetPropertyValue(string a, IntPtr b, IntPtr c);
        [PreserveSig] int SetPropertyValue(string a, IntPtr b, IntPtr c);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, int role);
    }
}
