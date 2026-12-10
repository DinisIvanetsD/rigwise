using Rigwise.Core.Services;
using Rigwise.Core.Util;
using Xunit;

namespace Rigwise.Tests;

[Collection("loc")]
public class ServiceManagerTests
{
    static ServiceInfo Svc(string name, bool running = true, ServiceStartMode mode = ServiceStartMode.Automatic, string? path = @"C:\Windows\system32\svchost.exe") =>
        new(name, name + " display", null, running, mode, path, "LocalSystem", ServiceManager.RiskOf(name));

    [Theory]
    [InlineData("wuauserv")]
    [InlineData("WinDefend")]
    [InlineData("MpsSvc")]
    [InlineData("BFE")]
    [InlineData("Appinfo")]
    public void Security_and_update_services_can_never_be_stopped_or_disabled(string name)
    {
        var s = Svc(name);
        Assert.Equal(ServiceRisk.Protected, s.Risk);
        Assert.False(s.CanStop);
        Assert.False(s.CanDisable);
        Assert.ThrowsAsync<InvalidOperationException>(() => ServiceManager.StopAsync(s)).GetAwaiter().GetResult();
        Assert.ThrowsAsync<InvalidOperationException>(() => ServiceManager.SetStartModeAsync(s, ServiceStartMode.Disabled)).GetAwaiter().GetResult();
    }

    [Fact]
    public void Critical_services_warn_and_cannot_be_disabled()
    {
        var s = Svc("RpcSs");
        Assert.Equal(ServiceRisk.Critical, s.Risk);
        Assert.True(s.CanStop);
        Assert.False(s.CanDisable);
        Assert.StartsWith("⚠", ServiceManager.StopConfirmText(s));
        Assert.DoesNotContain("⚠", ServiceManager.StopConfirmText(Svc("SysMain")));
    }

    [Theory]
    [InlineData("Auto", ServiceStartMode.Automatic)]
    [InlineData("Manual", ServiceStartMode.Manual)]
    [InlineData("Disabled", ServiceStartMode.Disabled)]
    [InlineData("Boot", ServiceStartMode.Boot)]
    [InlineData(null, ServiceStartMode.Unknown)]
    [InlineData("lixo", ServiceStartMode.Unknown)]
    public void Parses_wmi_start_mode(string? raw, ServiceStartMode expected) => Assert.Equal(expected, ServiceManager.ParseMode(raw));

    [Fact]
    public void Only_three_start_modes_reach_sc() =>
        Assert.Equal(new[] { "auto", "demand", "disabled", null, null, null },
            new[] { ServiceStartMode.Automatic, ServiceStartMode.Manual, ServiceStartMode.Disabled, ServiceStartMode.Boot, ServiceStartMode.System, ServiceStartMode.Unknown }
                .Select(ServiceManager.ScMode));

    [Theory]
    [InlineData("SysMain", true)]
    [InlineData("MSSQL$SQLEXPRESS", true)]
    [InlineData("a b", false)]
    [InlineData("x\" & calc", false)]
    [InlineData("x;y", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Service_names_are_validated(string? name, bool ok) => Assert.Equal(ok, ServiceManager.IsValidName(name));

    [Theory]
    [InlineData("evil start= auto & calc", "auto")]
    [InlineData("SysMain", "auto & calc")]
    [InlineData("SysMain", "boot")]
    public async Task Undo_refuses_tampered_history_before_running_anything(string name, string mode)
    {
        var data = new Dictionary<string, string> { ["name"] = name, ["mode"] = mode, ["running"] = "1" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => ServiceManager.UndoAsync(data));
    }

    [Fact]
    public async Task Undo_that_would_stop_or_disable_a_protected_service_does_nothing_and_says_so()
    {
        // sem admin nem simulação: se chegasse ao sc.exe, rebentava no Admin.Require
        var r = await ServiceManager.UndoAsync(new Dictionary<string, string> { ["name"] = "WinDefend", ["mode"] = "disabled", ["running"] = "0" });
        Assert.DoesNotContain("✓", r);
        Assert.Contains("WinDefend", r);
    }

    [Fact]
    public void Query_filters_running_third_party_and_text()
    {
        var all = new[] { Svc("SysMain"), Svc("Steam Client Service".Replace(" ", ""), path: @"C:\Program Files\Steam\steamservice.exe"), Svc("Spooler", running: false) };
        Assert.Equal(2, ServiceManager.Query(all, null, runningOnly: true, thirdPartyOnly: false).Count);
        Assert.Single(ServiceManager.Query(all, "", false, thirdPartyOnly: true));
        Assert.Single(ServiceManager.Query(all, "spool", false, false));
        Assert.Empty(ServiceManager.Query(Array.Empty<ServiceInfo>(), "x", true, true));
    }

    [Fact]
    public async Task List_honours_cancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ServiceManager.ListAsync(cts.Token));
    }
}

/// <summary>Mexe em Simulation.Enabled (global): corre na coleção "history", como os SimulationTests.</summary>
[Collection("history")]
public class ServiceManagerSimulationTests
{
    [Fact]
    public async Task Changes_go_through_the_simulation_guard()
    {
        Simulation.Enabled = true;
        try
        {
            var s = new ServiceInfo("SysMain", "SysMain", null, false, ServiceStartMode.Manual, null, null, ServiceRisk.Normal);
            await Assert.ThrowsAsync<SimulatedException>(() => ServiceManager.StartAsync(s));
            await Assert.ThrowsAsync<SimulatedException>(() => ServiceManager.SetStartModeAsync(s, ServiceStartMode.Automatic));
            await Assert.ThrowsAsync<SimulatedException>(() => ServiceManager.UndoAsync(new Dictionary<string, string> { ["name"] = "SysMain", ["mode"] = "demand" }));
        }
        finally { Simulation.Enabled = false; }
    }
}
