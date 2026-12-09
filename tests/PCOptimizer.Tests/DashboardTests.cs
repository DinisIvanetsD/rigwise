using PCOptimizer.Core;
using PCOptimizer.Core.Hardware;
using PCOptimizer.Core.Storage;
using Xunit;

namespace PCOptimizer.Tests;

public class DashboardTests
{
    [Theory]
    [InlineData(null, Severity.Info)] // sem leitura: nunca inventar um estado
    [InlineData(60, Severity.Ok)]
    [InlineData(85, Severity.Warning)]
    [InlineData(95, Severity.Critical)]
    public void CpuTemp_levels(int? c, Severity expected) => Assert.Equal(expected, Dashboard.CpuTemp(c));

    [Theory]
    [InlineData(null, Severity.Info)]
    [InlineData(70, Severity.Ok)]
    [InlineData(75, Severity.Warning)]
    [InlineData(83, Severity.Critical)]
    public void GpuTemp_levels(int? c, Severity expected) => Assert.Equal(expected, Dashboard.GpuTemp(c));

    [Theory]
    [InlineData(79u, Severity.Ok)]
    [InlineData(80u, Severity.Warning)]
    [InlineData(90u, Severity.Critical)]
    public void RamLoad_levels(uint pct, Severity expected) => Assert.Equal(expected, Dashboard.RamLoad(pct));

    [Theory]
    [InlineData(40, 200, Severity.Ok)]
    [InlineData(12, 60, Severity.Warning)]
    [InlineData(9, 60, Severity.Critical)]
    [InlineData(30, 8, Severity.Critical)] // disco pequeno: menos de 10 GB livres já é crítico
    public void SystemDisk_levels(double pct, double gb, Severity expected) => Assert.Equal(expected, Dashboard.SystemDiskFree(pct, gb));

    [Theory]
    [InlineData(0, 0, Severity.Ok)]
    [InlineData(1, 0, Severity.Warning)]
    [InlineData(3, 0, Severity.Critical)]
    [InlineData(0, 10, Severity.Warning)] // só desligares (podem ser falta de luz): suspeito, nunca crítico
    public void Stability_levels(int blue, int shutdowns, Severity expected) => Assert.Equal(expected, Dashboard.Stability(blue, shutdowns));

    [Theory]
    [InlineData(0, 0, 9, 100)]
    [InlineData(1, 2, 9, 68)]
    [InlineData(10, 0, 9, 5)]   // nunca abaixo de 5
    [InlineData(0, 0, 3, 100)]  // parcial: as verificações que falharam não tiram pontos (a interface diz "parcial")
    public void Health_score(int crit, int warn, int verified, int expected) => Assert.Equal(expected, Dashboard.HealthScore(crit, warn, verified));

    [Fact]
    public void No_verified_checks_means_no_score() => Assert.Null(Dashboard.HealthScore(0, 0, 0));

    [Theory]
    [InlineData(5, Dashboard.Freshness.Fresh)]
    [InlineData(20, Dashboard.Freshness.Stale)]
    [InlineData(60, Dashboard.Freshness.Expired)]
    public void Reading_age(int secondsAgo, Dashboard.Freshness expected)
    {
        var now = new DateTime(2026, 12, 9, 12, 0, 0);
        Assert.Equal(expected, Dashboard.Age(now.AddSeconds(-secondsAgo), now));
    }

    [Fact]
    public void Never_read_is_expired() => Assert.Equal(Dashboard.Freshness.Expired, Dashboard.Age(null, DateTime.Now));

    [Fact]
    public void Gpu_usage_takes_busiest_engine_of_main_adapter()
    {
        const string dgpu = "0x00000000_0x00011866", vgpu = "0x00000000_0x00013671";
        var engines = new[]
        {
            ($"pid_1_luid_{dgpu}_phys_0_eng_0_engtype_3D", 30.0),
            ($"pid_2_luid_{dgpu}_phys_0_eng_0_engtype_3D", 25.0),           // dois processos no 3D somam 55
            ($"pid_1_luid_{dgpu}_phys_0_eng_2_engtype_VideoDecode", 40.0),  // motor menos ocupado: não soma ao 3D
            ($"pid_3_luid_{vgpu}_phys_0_eng_0_engtype_3D", 90.0),           // placa virtual (sem memória dedicada)
        };
        var dedicated = new Dictionary<string, long> { [dgpu] = 2_000_000_000, [vgpu] = 0 };
        Assert.Equal(55, GpuEngine.Usage(engines, dedicated));
    }

    [Fact]
    public void Gpu_usage_without_counters_is_unknown_not_zero() =>
        Assert.Null(GpuEngine.Usage(Array.Empty<(string, double)>(), new Dictionary<string, long>()));

    [Fact]
    public void Gpu_usage_is_real_zero_when_idle() =>
        Assert.Equal(0, GpuEngine.Usage(new[] { ("pid_1_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 0.0) }, new Dictionary<string, long>()));

    [Theory]
    [InlineData(HealthLevel.Good, Severity.Ok)]
    [InlineData(HealthLevel.Warning, Severity.Warning)]
    [InlineData(HealthLevel.Bad, Severity.Critical)]
    [InlineData(HealthLevel.Unknown, Severity.Info)]
    public void Disk_levels(HealthLevel level, Severity expected) => Assert.Equal(expected, Dashboard.Disk(level));

    [Theory]
    [InlineData(null, Severity.Info)]
    [InlineData(97, Severity.Ok)]
    [InlineData(70, Severity.Warning)]
    [InlineData(50, Severity.Critical)]
    public void Battery_levels(int? pct, Severity expected) => Assert.Equal(expected, Dashboard.BatteryHealth(pct));

    [Theory]
    [InlineData("Microsoft Basic Display Adapter", true)]
    [InlineData("Microsoft Remote Display Adapter", true)]
    [InlineData("Parsec Virtual Display Adapter", true)]
    [InlineData("NVIDIA GeForce RTX 3070", false)]
    [InlineData("AMD Radeon RX 7800 XT", false)]
    public void Virtual_gpus_are_skipped(string name, bool isVirtual) => Assert.Equal(isVirtual, Dashboard.IsVirtualGpu(name));
}
