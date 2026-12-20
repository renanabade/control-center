using System.Runtime.InteropServices;
using System.Text.Json;

namespace WinControl.Services;

/// <summary>
/// Liga e desliga uma tela por vez, como o "Desconectar esta tela" das Configurações do Windows. Serve para a TV ou o
/// monitor que fica no cabo mesmo desligado: em standby, muita TV continua avisando que está ali e o Windows manda
/// janelas e o cursor para ela. A escolha vai para o banco de configurações do Windows, então ela continua valendo
/// quando a tela some e volta (TV ligada de novo, reinício do PC).
/// As telas são identificadas pelo ID do EDID, como no giro: dois monitores do mesmo modelo mudam juntos.
/// </summary>
public static class TelasLigadas
{
    public sealed record Tela(string Id, string Nome, bool Ligada);

    private const uint QdcAllPaths = 1, QdcOnlyActivePaths = 2;
    private const uint SdcApply = 0x80, SdcUseSupplied = 0x20, SdcAllowChanges = 0x400, SdcSaveToDatabase = 0x200;
    private const int PathActive = 1;
    private const uint ModeIdxInvalid = 0xFFFFFFFF;

    // DISPLAYCONFIG_PATH_INFO (72 bytes): origem nos primeiros 20, destino nos 48 seguintes, flags no fim
    private const int PathSize = 72, ModeSize = 64;
    private const int PathSrcAdapter = 0, PathSrcId = 8, PathSrcModeIdx = 12;
    private const int PathTargetAdapter = 20, PathTargetId = 28, PathTargetModeIdx = 32, PathOutputTech = 36;
    private const int PathTargetAvailable = 60, PathFlags = 68;

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint f, out uint np, out uint nm);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint f, ref uint np, IntPtr paths, ref uint nm, IntPtr modes, IntPtr topo);
    [DllImport("user32.dll")] private static extern int SetDisplayConfig(uint np, IntPtr paths, uint nm, IntPtr modes, uint flags);

    /// <summary>Caminhos e modos de uma consulta. Os ponteiros são liberados no Dispose.</summary>
    private sealed class Consulta : IDisposable
    {
        public IntPtr Paths, Modes;
        public uint Np, Nm;

        public static Consulta? Fazer(uint flags)
        {
            // a configuração pode mudar entre pedir o tamanho e consultar: aí o Windows pede para tentar de novo
            for (int tentativa = 0; tentativa < 3; tentativa++)
            {
                if (GetDisplayConfigBufferSizes(flags, out uint np, out uint nm) != 0) return null;
                var c = new Consulta
                {
                    Paths = Marshal.AllocHGlobal((int)Math.Max(1, np) * PathSize),
                    Modes = Marshal.AllocHGlobal((int)Math.Max(1, nm) * ModeSize),
                    Np = np, Nm = nm,
                };
                int r = QueryDisplayConfig(flags, ref c.Np, c.Paths, ref c.Nm, c.Modes, IntPtr.Zero);
                if (r == 0) return c;
                c.Dispose();
                if (r != 122) return null;   // ERROR_INSUFFICIENT_BUFFER
            }
            return null;
        }

        public int Int(int path, int off) => Marshal.ReadInt32(Paths, path * PathSize + off);
        public long Long(int path, int off) => Marshal.ReadInt64(Paths, path * PathSize + off);
        public bool Ativo(int path) => (Int(path, PathFlags) & PathActive) != 0;
        public (long, int) Destino(int path) => (Long(path, PathTargetAdapter), Int(path, PathTargetId));
        public (long, int) Origem(int path) => (Long(path, PathSrcAdapter), Int(path, PathSrcId));

        public void Dispose()
        {
            Marshal.FreeHGlobal(Paths);
            Marshal.FreeHGlobal(Modes);
        }
    }

    // tela de notebook: interna, eDP ou UDI embutido. Ela costuma não ter nome no EDID
    private static bool Interna(uint tech) => tech is 0x80000000 or 11 or 13;

    /// <summary>Todas as telas no cabo agora, ligadas ou não no Windows.</summary>
    public static List<Tela> Listar()
    {
        var telas = new List<Tela>();
        using var c = Consulta.Fazer(QdcAllPaths);
        if (c == null) return telas;
        var vistos = new HashSet<(long, int)>();
        // os ativos primeiro: assim a tela aparece como ligada mesmo que outro caminho para ela esteja inativo
        foreach (int i in Enumerable.Range(0, (int)c.Np).OrderByDescending(c.Ativo))
        {
            if (c.Int(i, PathTargetAvailable) == 0 || !vistos.Add(c.Destino(i))) continue;
            var (caminho, nome) = Rotation.TargetDevice(c.Paths, i);
            string id = Rotation.IdDoEdid(caminho);
            if (id.Length == 0 || telas.Any(t => t.Id == id)) continue;
            if (nome.Length == 0) nome = Interna((uint)c.Int(i, PathOutputTech)) ? "Notebook" : id;
            telas.Add(new(id, nome, c.Ativo(i)));
        }
        return telas;
    }

    public static bool Ligada(string id) => Listar().FirstOrDefault(t => t.Id == id)?.Ligada ?? false;

    /// <summary>Liga ou desliga a tela. Nunca desliga a última tela ligada.</summary>
    public static (bool ok, string desc) Definir(string id, bool ligar)
    {
        id = id.ToUpperInvariant();
        var (ok, desc) = ligar ? Ligar(id) : Desligar(id);
        Log.Write($"Tela {id}: {desc}");
        if (ok)
        {
            Screens.Refresh();   // os controles de brilho seguem as telas ligadas
            Bus.Notify();
        }
        return (ok, desc);
    }

    /// <summary>Para o atalho: liga a tela escolhida se estiver desligada, e o contrário.</summary>
    public static (bool ok, string desc) Alternar()
    {
        string id = Conforto.Texto("tela_alternar");
        if (id.Length == 0) return (false, "Escolha a tela do atalho em Configurações > Aparelhos.");
        var tela = Listar().FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (tela == null) return (false, "A tela escolhida não está conectada.");
        return Definir(tela.Id, !tela.Ligada);
    }

    private static int Aplicar(IntPtr paths, uint np, IntPtr modes, uint nm) =>
        SetDisplayConfig(np, paths, nm, modes, SdcApply | SdcUseSupplied | SdcAllowChanges | SdcSaveToDatabase);

    private static string Id(Consulta c, int i) => Rotation.IdDoEdid(Rotation.TargetDevice(c.Paths, i).caminho);

    // ---------------- como a tela estava ----------------
    // Ligada de volta sem modo, o Windows põe a tela à direita de tudo e na resolução que ele quiser. Por isso, ao
    // desligar, guardamos posição, resolução e frequência dela, e devolvemos ao ligar.
    private static string Arquivo => Path.Combine(AppPaths.Dir, "telas.json");

    private sealed record Lembranca(string Caminho, string Origem, string Destino);

    private static Dictionary<string, Lembranca> Lembradas()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, Lembranca>>(File.ReadAllText(Arquivo)) ?? new(); }
        catch { return new(); }   // sem arquivo ou estragado: liga do jeito do Windows
    }

    private static byte[] Bytes(IntPtr p, int off, int n)
    {
        var b = new byte[n];
        Marshal.Copy(p + off, b, 0, n);
        return b;
    }

    private static void Lembrar(string id, Consulta c, int i)
    {
        uint src = (uint)c.Int(i, PathSrcModeIdx), tgt = (uint)c.Int(i, PathTargetModeIdx);
        if (src >= c.Nm || tgt >= c.Nm) return;
        var todas = Lembradas();
        todas[id] = new(Convert.ToBase64String(Bytes(c.Paths, i * PathSize, PathSize)),
                        Convert.ToBase64String(Bytes(c.Modes, (int)src * ModeSize, ModeSize)),
                        Convert.ToBase64String(Bytes(c.Modes, (int)tgt * ModeSize, ModeSize)));
        try { File.WriteAllText(Arquivo, JsonSerializer.Serialize(todas)); }
        catch (Exception e) { Log.Write($"Não consegui guardar como a tela {id} estava: {e.Message}"); }
    }

    private static (bool, string) Desligar(string id)
    {
        using var c = Consulta.Fazer(QdcOnlyActivePaths);
        if (c == null) return (false, "Erro ao consultar as telas.");
        var ficam = Enumerable.Range(0, (int)c.Np).Where(i => Id(c, i) != id).ToList();
        if (ficam.Count == c.Np) return (true, "já estava desligada");
        if (ficam.Count == 0) return (false, "É a única tela ligada: desligá-la apagaria tudo.");
        Lembrar(id, c, Enumerable.Range(0, (int)c.Np).First(i => Id(c, i) == id));

        IntPtr novos = Marshal.AllocHGlobal(ficam.Count * PathSize);
        try
        {
            for (int k = 0; k < ficam.Count; k++)
                for (int b = 0; b < PathSize; b += 4)
                    Marshal.WriteInt32(novos, k * PathSize + b, c.Int(ficam[k], b));
            int r = Aplicar(novos, (uint)ficam.Count, c.Modes, c.Nm);
            if (r != 0)
            {
                // Ao desligar o monitor principal (posição 0,0), o Windows recusa os modos antigos (erro 87):
                // limpando os índices, ele promove automaticamente uma das telas restantes a principal.
                for (int k = 0; k < ficam.Count; k++)
                {
                    Marshal.WriteInt32(novos, k * PathSize + PathSrcModeIdx, unchecked((int)ModeIdxInvalid));
                    Marshal.WriteInt32(novos, k * PathSize + PathTargetModeIdx, unchecked((int)ModeIdxInvalid));
                }
                r = Aplicar(novos, (uint)ficam.Count, IntPtr.Zero, 0);
            }
            return r == 0 ? (true, "desligada") : (false, $"O Windows recusou desligar a tela (código {r}).");
        }
        finally { Marshal.FreeHGlobal(novos); }
    }

    private static (bool, string) Ligar(string id)
    {
        using var c = Consulta.Fazer(QdcAllPaths);
        if (c == null) return (false, "Erro ao consultar as telas.");
        var ativos = Enumerable.Range(0, (int)c.Np).Where(c.Ativo).ToList();
        if (ativos.Any(i => Id(c, i) == id)) return (true, "já estava ligada");

        // um caminho inativo até a tela, saindo de uma origem que nenhuma tela ligada usa.
        // Com duas placas de vídeo, prefere a origem da mesma placa da saída: é o que o Windows faria
        var usadas = ativos.Select(c.Origem).ToHashSet();
        int escolhido = Enumerable.Range(0, (int)c.Np)
            .Where(i => !c.Ativo(i) && c.Int(i, PathTargetAvailable) != 0 && !usadas.Contains(c.Origem(i)) && Id(c, i) == id)
            .OrderByDescending(i => c.Long(i, PathSrcAdapter) == c.Long(i, PathTargetAdapter))
            .DefaultIfEmpty(-1).First();
        if (escolhido < 0) return (false, "A tela não está conectada, ou a placa de vídeo não tem saída livre para ela.");

        var lista = ativos.Append(escolhido).ToList();
        int nova = ativos.Count * PathSize;
        IntPtr novos = Marshal.AllocHGlobal(lista.Count * PathSize);
        IntPtr modos = Marshal.AllocHGlobal(((int)c.Nm + 2) * ModeSize);
        try
        {
            for (int k = 0; k < lista.Count; k++)
                for (int b = 0; b < PathSize; b += 4)
                    Marshal.WriteInt32(novos, k * PathSize + b, c.Int(lista[k], b));
            Marshal.WriteInt32(novos, nova + PathFlags, PathActive);
            for (int b = 0; b < c.Nm * ModeSize; b += 4) Marshal.WriteInt32(modos, b, Marshal.ReadInt32(c.Modes, b));

            // primeiro, como ela estava antes de desligar; se o Windows recusar (os outros monitores mudaram de lugar,
            // a TV agora tem outra resolução), deixa ele escolher
            if (Lembradas().TryGetValue(id, out var antes) && Restaurar(antes, novos, nova, modos, c.Nm)
                && Aplicar(novos, (uint)lista.Count, modos, c.Nm + 2) == 0)
                return (true, "ligada");

            // Restaura o caminho original (sem os bytes 40..60 sobrescritos por Restaurar) para o Windows aceitar o fallback
            for (int b = 0; b < PathSize; b += 4)
                Marshal.WriteInt32(novos, nova + b, c.Int(escolhido, b));
            Marshal.WriteInt32(novos, nova + PathFlags, PathActive);
            Marshal.WriteInt32(novos, nova + PathSrcModeIdx, unchecked((int)ModeIdxInvalid));
            Marshal.WriteInt32(novos, nova + PathTargetModeIdx, unchecked((int)ModeIdxInvalid));
            int r = Aplicar(novos, (uint)lista.Count, c.Modes, c.Nm);
            if (r != 0)
            {
                // Último recurso: limpa os índices de modo de todos os caminhos e deixa o Windows escolher tudo
                for (int k = 0; k < lista.Count; k++)
                {
                    Marshal.WriteInt32(novos, k * PathSize + PathSrcModeIdx, unchecked((int)ModeIdxInvalid));
                    Marshal.WriteInt32(novos, k * PathSize + PathTargetModeIdx, unchecked((int)ModeIdxInvalid));
                }
                r = Aplicar(novos, (uint)lista.Count, IntPtr.Zero, 0);
            }
            return r == 0 ? (true, "ligada") : (false, $"O Windows recusou ligar a tela (código {r}).");
        }
        finally
        {
            Marshal.FreeHGlobal(novos);
            Marshal.FreeHGlobal(modos);
        }
    }

    /// <summary>
    /// Põe no caminho novo o que foi guardado: rotação, escala e frequência no caminho, e os dois modos (posição e
    /// resolução na origem, sinal na saída) no fim da lista de modos, apontando para a origem e a saída de agora.
    /// </summary>
    private static bool Restaurar(Lembranca antes, IntPtr novos, int nova, IntPtr modos, uint nm)
    {
        byte[] caminho, origem, destino;
        try
        {
            (caminho, origem, destino) = (Convert.FromBase64String(antes.Caminho), Convert.FromBase64String(antes.Origem),
                                          Convert.FromBase64String(antes.Destino));
        }
        catch (FormatException) { return false; }
        if (caminho.Length != PathSize || origem.Length != ModeSize || destino.Length != ModeSize) return false;

        // rotação, escala, frequência e varredura: de 40 a 60 no caminho
        Marshal.Copy(caminho, 40, novos + nova + 40, 20);
        int mo = (int)nm * ModeSize;
        Marshal.Copy(origem, 0, modos + mo, ModeSize);
        Marshal.Copy(destino, 0, modos + mo + ModeSize, ModeSize);
        // DISPLAYCONFIG_MODE_INFO: tipo em 0, id em 4, placa em 8
        Marshal.WriteInt32(modos, mo + 4, Marshal.ReadInt32(novos, nova + PathSrcId));
        Marshal.WriteInt64(modos, mo + 8, Marshal.ReadInt64(novos, nova + PathSrcAdapter));
        Marshal.WriteInt32(modos, mo + ModeSize + 4, Marshal.ReadInt32(novos, nova + PathTargetId));
        Marshal.WriteInt64(modos, mo + ModeSize + 8, Marshal.ReadInt64(novos, nova + PathTargetAdapter));
        Marshal.WriteInt32(novos, nova + PathSrcModeIdx, (int)nm);
        Marshal.WriteInt32(novos, nova + PathTargetModeIdx, (int)nm + 1);
        return true;
    }
}
