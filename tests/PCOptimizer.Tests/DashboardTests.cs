using PCOptimizer.Core;
using PCOptimizer.Core.Hardware;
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
    [InlineData("Microsoft Basic Display Adapter", true)]
    [InlineData("Microsoft Remote Display Adapter", true)]
    [InlineData("Parsec Virtual Display Adapter", true)]
    [InlineData("NVIDIA GeForce RTX 3070", false)]
    [InlineData("AMD Radeon RX 7800 XT", false)]
    public void Virtual_gpus_are_skipped(string name, bool isVirtual) => Assert.Equal(isVirtual, Dashboard.IsVirtualGpu(name));
}
