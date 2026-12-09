using System.Management;
using PCOptimizer.Core.Storage;
using PCOptimizer.Core.Util;

namespace PCOptimizer.Core.Hardware;

/// <summary>Os nomes das peças principais, lidos uma vez (não mudam enquanto a app está aberta).</summary>
/// <param name="CpuName">Nome do processador.</param>
/// <param name="CpuBaseGHz">Velocidade base, para o <see cref="CpuThermal.Read"/> calcular a velocidade real.</param>
/// <param name="GpuNames">As placas gráficas físicas (sem os adaptadores virtuais/remotos).</param>
/// <param name="RamSummary">Ex.: "32 GB DDR4 · 3600 MT/s".</param>
/// <param name="SystemDiskName">O disco físico onde está o Windows, se o Windows o disser.</param>
public sealed record HardwareNames(string CpuName, double CpuBaseGHz, IReadOnlyList<string> GpuNames, string? RamSummary, string? SystemDiskName);

/// <summary>
/// O que o painel do Início precisa: os nomes das peças e os limites que transformam uma medição em
/// Bom / Atenção / Crítico. Os limites são os mesmos que o resto da app já usa (Monitor, Diagnóstico, Componentes).
/// </summary>
public static class Dashboard
{
    /// <summary>A partir daqui o processador já está quente (o <see cref="CpuThermal.HotC"/> é quando abranda).</summary>
    public const int CpuWarmC = 85;
    /// <summary>A partir daqui a placa gráfica já está quente (o <see cref="Sensors.GpuHotC"/> é o aviso a sério).</summary>
    public const int GpuWarmC = 75;

    public static Severity CpuTemp(int? c) => c switch
    {
        null => Severity.Info,
        >= CpuThermal.HotC => Severity.Critical,
        >= CpuWarmC => Severity.Warning,
        _ => Severity.Ok,
    };

    public static Severity GpuTemp(int? c) => c switch
    {
        null => Severity.Info,
        >= Sensors.GpuHotC => Severity.Critical,
        >= GpuWarmC => Severity.Warning,
        _ => Severity.Ok,
    };

    /// <summary>Os mesmos limites da barra de RAM do Monitor.</summary>
    public static Severity RamLoad(uint percent) => percent >= 90 ? Severity.Critical : percent >= 80 ? Severity.Warning : Severity.Ok;

    /// <summary>Os mesmos limites do DiskCheck para o disco do Windows.</summary>
    public static Severity SystemDiskFree(double freePercent, double freeGb) =>
        freePercent < 10 || freeGb < 10 ? Severity.Critical : freePercent < 15 ? Severity.Warning : Severity.Ok;

    /// <summary>
    /// Estabilidade no período. Um ecrã azul é um crash confirmado (três já é um padrão). Um "desligou-se de repente"
    /// só é suspeito (pode ter sido falta de luz ou o botão): nunca passa de Atenção sozinho.
    /// </summary>
    public static Severity Stability(int blueScreens, int suddenShutdowns) =>
        blueScreens >= 3 ? Severity.Critical : blueScreens >= 1 || suddenShutdowns >= 1 ? Severity.Warning : Severity.Ok;

    /// <summary>
    /// Pontuação de saúde: começa em 100 e cada problema do diagnóstico tira pontos (crítico −20, aviso −6), com
    /// mínimo de 5. As verificações que não correram não tiram nem dão pontos: a pontuação fica "parcial".
    /// Sem nenhuma verificação feita não há pontuação (null), em vez de um 100 inventado.
    /// </summary>
    public static int? HealthScore(int critical, int warnings, int verifiedChecks) =>
        verifiedChecks <= 0 ? null : Math.Clamp(100 - critical * 20 - warnings * 6, 5, 100);

    public enum Freshness { Fresh, Stale, Expired }

    /// <summary>Leituras de há mais de 12 s já são antigas (mostram-se com a idade); de há mais de 30 s deixam de se mostrar.</summary>
    public static Freshness Age(DateTime? lastOk, DateTime now) => lastOk is not DateTime t ? Freshness.Expired
        : now - t <= TimeSpan.FromSeconds(12) ? Freshness.Fresh
        : now - t <= TimeSpan.FromSeconds(30) ? Freshness.Stale
        : Freshness.Expired;

    /// <summary>O estado SMART que o Windows dá ao disco (ver <see cref="DiskHealthInfo.Level"/>).</summary>
    public static Severity Disk(HealthLevel level) => level switch
    {
        HealthLevel.Bad => Severity.Critical,
        HealthLevel.Warning => Severity.Warning,
        HealthLevel.Good => Severity.Ok,
        _ => Severity.Info,
    };

    /// <summary>Os mesmos limites do aviso da bateria nos Componentes.</summary>
    public static Severity BatteryHealth(int? percent) => percent switch
    {
        null => Severity.Info,
        < Battery.ReplacePercent => Severity.Critical,
        < Battery.WornPercent => Severity.Warning,
        _ => Severity.Ok,
    };

    /// <summary>Adaptadores que não são uma placa gráfica de verdade (ecrã básico, ambiente de trabalho remoto, ecrãs virtuais).</summary>
    public static bool IsVirtualGpu(string name) =>
        name.Contains("Basic", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Remote", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Parsec", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Mirage", StringComparison.OrdinalIgnoreCase);

    public static HardwareNames ReadNames()
    {
        var cpu = "CPU";
        var baseGHz = 0.0;
        Wmi.Each("SELECT Name, MaxClockSpeed FROM Win32_Processor", o =>
        {
            cpu = o["Name"]?.ToString()?.Trim() ?? cpu;
            baseGHz = Convert.ToDouble(o["MaxClockSpeed"] ?? 0) / 1000;
        });

        var gpus = new List<string>();
        Wmi.Each("SELECT Name FROM Win32_VideoController", o =>
        {
            if (o["Name"]?.ToString()?.Trim() is { Length: > 0 } n && !IsVirtualGpu(n)) gpus.Add(n);
        });

        string? ram = null;
        long total = 0;
        int speed = 0, type = 0;
        Wmi.Each("SELECT Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType FROM Win32_PhysicalMemory", o =>
        {
            total += Convert.ToInt64(o["Capacity"] ?? 0L);
            var s = Convert.ToInt32(o["ConfiguredClockSpeed"] ?? 0);
            if (s == 0) s = Convert.ToInt32(o["Speed"] ?? 0);
            speed = speed == 0 ? s : Math.Min(speed, s);
            type = Convert.ToInt32(o["SMBIOSMemoryType"] ?? 0);
        });
        if (total > 0)
        {
            var kind = type switch { 26 => "DDR4", 34 => "DDR5", 24 => "DDR3", _ => "RAM" };
            ram = $"{SystemInfo.FormatBytes(total)} {kind}" + (speed > 0 ? $" · {speed} MT/s" : "");
        }

        return new HardwareNames(cpu, baseGHz, gpus, ram, SystemDiskName());
    }

    /// <summary>O nome do disco físico onde está o Windows (partição da letra do sistema → número do disco → disco).</summary>
    static string? SystemDiskName()
    {
        try
        {
            var letter = (Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\")[0];
            const string ns = @"root\Microsoft\Windows\Storage";
            uint? number = null;
            using (var parts = new ManagementObjectSearcher(ns, $"SELECT DiskNumber FROM MSFT_Partition WHERE DriveLetter = '{letter}'"))
                foreach (var p in parts.Get())
                    using (p) number ??= Convert.ToUInt32(p["DiskNumber"]);
            if (number is null) return null;
            using var disks = new ManagementObjectSearcher(ns, $"SELECT FriendlyName FROM MSFT_PhysicalDisk WHERE DeviceId = '{number}'");
            foreach (var d in disks.Get())
                using (d) return d["FriendlyName"]?.ToString()?.Trim();
        }
        catch { } // sem o fornecedor de armazenamento (raro): o cartão mostra só a letra do disco
        return null;
    }
}
