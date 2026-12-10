using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Rigwise.Core.History;
using Rigwise.Core.Util;

namespace Rigwise.Core.Monitoring;

/// <summary>Um processo (por PID). Path null = o Windows não deixa ler (processo protegido ou de outro utilizador).</summary>
public sealed record ProcessRow(int Pid, string Name, double CpuPercent, double MemoryMb, int Threads, string? Path, DateTime? Started, bool IsProtected)
{
    /// <summary>Pode ser terminado pela app (não é do sistema nem a própria app).</summary>
    public bool CanEnd => !IsProtected && Pid > 4 && Pid != Environment.ProcessId;
}

public enum ProcessSort { Cpu, Memory, Name }

/// <summary>Leitura crua de um processo, para calcular a CPU entre duas leituras.</summary>
public readonly record struct ProcessRaw(int Pid, string Name, double CpuMs, long PrivateBytes, int Threads, string? Path, DateTime? Started);

/// <summary>
/// Gestor de processos avançado (por PID, ao contrário do <see cref="ResourceMonitor"/>, que soma por app).
/// Mostra uso, caminho e hora de arranque. Terminar só com confirmação na UI e nunca processos do sistema
/// (<see cref="ProcessSampler.Protected"/>). Nunca classifica nada como malware: gastar recursos não é prova de nada.
/// </summary>
public static class ProcessManager
{
    /// <summary>Duas leituras separadas por <paramref name="interval"/> para calcular a CPU de cada processo.</summary>
    public static async Task<List<ProcessRow>> SnapshotAsync(TimeSpan interval, CancellationToken ct = default)
    {
        var before = await Task.Run(Take, ct);
        var t0 = DateTime.UtcNow;
        await Task.Delay(interval, ct);
        var after = await Task.Run(Take, ct);
        return Diff(before, after, (DateTime.UtcNow - t0).TotalMilliseconds, Environment.ProcessorCount);
    }

    public static List<ProcessRaw> Take()
    {
        var list = new List<ProcessRaw>();
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                try
                {
                    if (p.Id == 0) continue;
                    double cpu = 0;
                    DateTime? started = null;
                    try { cpu = p.TotalProcessorTime.TotalMilliseconds; started = p.StartTime; } catch { /* sem acesso */ }
                    list.Add(new ProcessRaw(p.Id, p.ProcessName, cpu, p.PrivateMemorySize64, p.Threads.Count, ImagePath(p.Id), started));
                }
                catch { /* terminou entretanto */ }
            }
        return list;
    }

    /// <summary>Junta duas leituras (puro). Um PID reutilizado (arranque diferente) não herda a CPU do anterior.</summary>
    public static List<ProcessRow> Diff(IReadOnlyList<ProcessRaw> before, IReadOnlyList<ProcessRaw> after, double elapsedMs, int cores)
    {
        var prev = new Dictionary<int, ProcessRaw>();
        foreach (var b in before) prev[b.Pid] = b;
        var capacity = elapsedMs * Math.Max(1, cores);
        return after.Select(a =>
        {
            double cpu = 0;
            if (capacity > 0 && prev.TryGetValue(a.Pid, out var b) && b.Name == a.Name && b.Started == a.Started)
                cpu = Math.Clamp((a.CpuMs - b.CpuMs) / capacity * 100, 0, 100);
            return new ProcessRow(a.Pid, a.Name, cpu, Math.Max(0, a.PrivateBytes) / 1048576.0, a.Threads, a.Path, a.Started,
                ProcessSampler.Protected.Contains(a.Name) || ProcessSampler.Ignored.Contains(a.Name));
        }).ToList();
    }

    /// <summary>Filtra pelo nome, PID ou caminho e ordena (puro).</summary>
    public static List<ProcessRow> Query(IEnumerable<ProcessRow> rows, string? filter, ProcessSort sort)
    {
        var f = filter?.Trim();
        var q = string.IsNullOrEmpty(f) ? rows : rows.Where(r =>
            r.Name.Contains(f, StringComparison.OrdinalIgnoreCase) || r.Pid.ToString() == f ||
            (r.Path?.Contains(f, StringComparison.OrdinalIgnoreCase) ?? false));
        return (sort switch
        {
            ProcessSort.Memory => q.OrderByDescending(r => r.MemoryMb),
            ProcessSort.Name => q.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Pid),
            _ => q.OrderByDescending(r => r.CpuPercent).ThenByDescending(r => r.MemoryMb),
        }).ToList();
    }

    /// <summary>
    /// Termina UM processo. A UI pede confirmação antes. Recusa os do sistema e confere que o PID
    /// ainda é o mesmo processo (nome + hora de arranque), para não matar outro que reutilizou o número.
    /// </summary>
    public static string End(ProcessRow row)
    {
        if (!row.CanEnd) throw new InvalidOperationException(Loc.T($"{row.Name} é um processo do Windows: a app não o termina."));
        Simulation.Guard(Loc.T($"terminar {row.Name} (PID {row.Pid})"));
        Process p;
        try { p = Process.GetProcessById(row.Pid); }
        catch (ArgumentException) { return Loc.T($"{row.Name} já tinha terminado."); }
        using (p)
        {
            DateTime? started = null;
            try { started = p.StartTime; } catch { }
            if (p.ProcessName != row.Name || (row.Started != null && started != null && started != row.Started))
                return Loc.T($"{row.Name} já tinha terminado.");
            try { p.Kill(); p.WaitForExit(3000); }
            catch (System.ComponentModel.Win32Exception)
            {
                throw new InvalidOperationException(Admin.IsElevated
                    ? Loc.T($"O Windows não deixou terminar {row.Name}.")
                    : Loc.T($"Não foi possível terminar {row.Name}: pode precisar de administrador."));
            }
            catch (InvalidOperationException) { return Loc.T($"{row.Name} já tinha terminado."); }
        }
        ChangeLog.Record(ChangeKind.Process, Loc.T($"Processo terminado: {row.Name}"),
            $"PID {row.Pid}. {row.Path}".Trim());
        return Loc.T($"✓ {row.Name} terminado.");
    }

    public static void OpenLocation(string path) => Shell.Open("explorer.exe", $"/select,\"{path}\"");

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

    /// <summary>Caminho do executável com o acesso mínimo (funciona sem admin na maioria dos processos).</summary>
    static string? ImagePath(int pid)
    {
        var h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally { CloseHandle(h); }
    }
}
