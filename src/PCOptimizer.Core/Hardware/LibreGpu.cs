using LibreHardwareMonitor.Hardware;
using PCOptimizer.Core.Util;

namespace PCOptimizer.Core.Hardware;

/// <summary>
/// Temperatura e uso das placas AMD e Intel pelo LibreHardwareMonitor: AMD pelo ADL do driver da AMD, Intel pela
/// biblioteca IGCL do driver da Intel. Não precisa de administrador nem do PawnIO. As NVIDIA ficam de fora (vêm do
/// nvidia-smi). Nem todas as placas dão temperatura: sem sensor, a leitura vem sem ela, nunca a 0.
/// </summary>
public static class LibreGpu
{
    /// <summary>Uma temperatura de GPU só se aceita entre estes valores (0 ou 255 são "sem leitura" em alguns drivers).</summary>
    public const int MinC = 1, MaxC = 120;

    static readonly object Gate = new();
    static Computer? _computer;
    static bool? _hasCandidates;

    /// <summary>
    /// Lista vazia = não há placa AMD ou Intel; null = há, mas a leitura falhou. O LibreHardwareMonitor abre-se uma vez
    /// (~0,2 s) e fica aberto. Uma leitura que já começou não se interrompe (é uma chamada ao driver, ~0,1 s).
    /// </summary>
    public static Task<List<GpuSensor>?> ReadAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        ct.ThrowIfCancellationRequested();
        // só se abre o LibreHardwareMonitor se o Windows disser que há uma placa AMD ou Intel
        _hasCandidates ??= HasAmdOrIntel();
        if (_hasCandidates == false) return new List<GpuSensor>();
        lock (Gate)
        {
            try
            {
                if (_computer is null)
                {
                    var c = new Computer { IsGpuEnabled = true };
                    c.Open();
                    _computer = c;
                    AppDomain.CurrentDomain.ProcessExit += (_, _) => { lock (Gate) { _computer?.Close(); _computer = null; } };
                }
                var list = new List<GpuSensor>();
                foreach (var h in _computer.Hardware.Where(h => h.HardwareType is HardwareType.GpuAmd or HardwareType.GpuIntel))
                {
                    ct.ThrowIfCancellationRequested();
                    h.Update();
                    list.Add(FromSensors(h.Name, h.Sensors.Select(s => (s.SensorType, s.Name, s.Value)).ToList()));
                }
                return list;
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                // o driver pode ter mudado (atualização, placa desligada): fecha e volta a abrir na próxima leitura
                try { _computer?.Close(); } catch { }
                _computer = null;
                return (List<GpuSensor>?)null;
            }
        }
    }, ct);

    /// <summary>
    /// Escolhe os sensores de uma placa: a temperatura do núcleo ("GPU Core", senão a primeira válida, nunca a
    /// "Hot Spot", que é sempre mais alta) e o uso do núcleo. Valores fora de <see cref="MinC"/>–<see cref="MaxC"/> descartam-se.
    /// </summary>
    public static GpuSensor FromSensors(string name, IReadOnlyList<(SensorType Type, string Name, float? Value)> sensors)
    {
        static bool ValidTemp(float? v) => v is >= MinC and <= MaxC;
        var temps = sensors.Where(s => s.Type == SensorType.Temperature && ValidTemp(s.Value)).ToList();
        var temp = temps.FirstOrDefault(s => s.Name == "GPU Core").Value
                   ?? temps.FirstOrDefault(s => !s.Name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase) && !s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase)).Value;
        var load = sensors.FirstOrDefault(s => s.Type == SensorType.Load && s.Name == "GPU Core" && s.Value is >= 0 and <= 100).Value;
        var power = sensors.FirstOrDefault(s => s.Type == SensorType.Power && s.Value is > 0).Value;
        var fan = sensors.FirstOrDefault(s => s.Type == SensorType.Control && s.Value is >= 0 and <= 100).Value;
        return new GpuSensor(name, temp is float t ? (int)Math.Round(t) : null, fan is float f ? (int)Math.Round(f) : null,
            power is float p ? Math.Round(p, 1) : null, load is float l ? (int)Math.Round(l) : null);
    }

    static bool HasAmdOrIntel()
    {
        var found = false;
        try
        {
            Wmi.Query("SELECT Name, AdapterCompatibility FROM Win32_VideoController", TimeSpan.FromSeconds(5), CancellationToken.None, o =>
            {
                var text = $"{o["AdapterCompatibility"]} {o["Name"]}";
                if (text.Contains("Intel", StringComparison.OrdinalIgnoreCase) || text.Contains("AMD", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("Advanced Micro", StringComparison.OrdinalIgnoreCase) || text.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
                    found = true;
            });
        }
        catch { return true; } // sem resposta do WMI: tenta o LibreHardwareMonitor na mesma
        return found;
    }
}
