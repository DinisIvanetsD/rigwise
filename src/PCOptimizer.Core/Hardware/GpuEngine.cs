using System.Globalization;
using System.Text.RegularExpressions;
using PCOptimizer.Core.Util;

namespace PCOptimizer.Core.Hardware;

/// <summary>
/// Uso da placa gráfica pelos contadores do Windows (os mesmos do Gestor de Tarefas). Funciona com qualquer marca
/// (AMD, Intel, NVIDIA) e sem administrador, mas só dá o uso: a temperatura não vem por aqui.
/// </summary>
public static partial class GpuEngine
{
    /// <summary>
    /// O uso da placa principal, em %. A placa principal é a que tem mais memória dedicada em uso (as placas virtuais
    /// e de ambiente remoto têm 0). O uso de uma placa é o do motor mais ocupado (3D, vídeo, cópia…), como no
    /// Gestor de Tarefas; dentro de um motor somam-se os processos. Null quando não há contadores.
    /// </summary>
    public static double? Usage(IEnumerable<(string Instance, double Percent)> engines, IReadOnlyDictionary<string, long> dedicatedByLuid)
    {
        var byLuid = engines
            .Select(e => (Match: EngineName().Match(e.Instance), e.Percent))
            .Where(x => x.Match.Success)
            .GroupBy(x => x.Match.Groups["luid"].Value)
            .ToDictionary(g => g.Key, g => g.GroupBy(x => x.Match.Groups["type"].Value).Max(t => t.Sum(x => x.Percent)));
        if (byLuid.Count == 0) return null;
        var main = byLuid.Keys
            .OrderByDescending(l => dedicatedByLuid.TryGetValue(l, out var d) ? d : 0)
            .ThenByDescending(l => byLuid[l])
            .First();
        return Math.Clamp(byLuid[main], 0, 100);
    }

    /// <summary>Tempo limite de cada consulta ao WMI (normalmente demora ~0,3 s).</summary>
    public static readonly TimeSpan WmiTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Lê os contadores agora (WMI). Null quando o Windows não os tem (Windows antigo ou sem driver WDDM 2) ou não
    /// respondeu a tempo. Cancelar lança OperationCanceledException (ver <see cref="Wmi.Query"/>: o que já está a
    /// correr no WMI acaba sozinho, até ao tempo limite).
    /// </summary>
    public static double? Read(CancellationToken ct = default)
    {
        try
        {
            var engines = new List<(string, double)>();
            Wmi.Query("SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine", WmiTimeout, ct,
                o => engines.Add((o["Name"]?.ToString() ?? "", Convert.ToDouble(o["UtilizationPercentage"] ?? 0, CultureInfo.InvariantCulture))));

            var dedicated = new Dictionary<string, long>();
            Wmi.Query("SELECT Name, DedicatedUsage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUAdapterMemory", WmiTimeout, ct, o =>
            {
                if (AdapterName().Match(o["Name"]?.ToString() ?? "") is { Success: true } m)
                    dedicated[m.Groups["luid"].Value] = Convert.ToInt64(o["DedicatedUsage"] ?? 0L);
            });

            return Usage(engines, dedicated);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    // ex.: "pid_18132_luid_0x00000000_0x00011866_phys_0_eng_0_engtype_3D"
    [GeneratedRegex(@"luid_(?<luid>0x[0-9a-fA-F]+_0x[0-9a-fA-F]+)_phys_\d+_eng_\d+_engtype_(?<type>.+)$")]
    private static partial Regex EngineName();

    // ex.: "luid_0x00000000_0x00011866_phys_0"
    [GeneratedRegex(@"luid_(?<luid>0x[0-9a-fA-F]+_0x[0-9a-fA-F]+)_phys_\d+")]
    private static partial Regex AdapterName();
}
