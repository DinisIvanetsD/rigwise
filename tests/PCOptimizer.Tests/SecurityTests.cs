using PCOptimizer.Core.Drivers;
using PCOptimizer.Core.Gaming;
using PCOptimizer.Core.Network;
using PCOptimizer.Core.Optimization;
using PCOptimizer.Core.Updates;
using Xunit;

namespace PCOptimizer.Tests;

/// <summary>Dados que vêm de ficheiros editáveis sem admin ou da internet, antes de chegarem a algo que corre como admin.</summary>
[Collection("loc")]
public class SecurityTests
{
    [Fact]
    public void Dns_revert_builds_the_script_from_a_clean_backup()
    {
        Assert.Equal("Set-DnsClientServerAddress -InterfaceIndex 12 -ResetServerAddresses", DnsChanger.RevertScript("12", ""));
        Assert.Equal("Set-DnsClientServerAddress -InterfaceIndex 12 -ServerAddresses @('192.168.1.1','2606:4700::1111')",
            DnsChanger.RevertScript("12", "192.168.1.1, 2606:4700::1111"));
    }

    [Theory]
    [InlineData("12; Start-Process calc", "")]
    [InlineData(null, "")]
    [InlineData("-1", "")]
    [InlineData("12", "1.1.1.1 $(calc)")]
    public void Dns_revert_refuses_an_edited_backup(string? ifIndex, string servers) =>
        Assert.Throws<InvalidOperationException>(() => DnsChanger.RevertScript(ifIndex, servers));

    [Theory]
    [InlineData("https://github.com/DinisIvanetsD/rigwise/releases/download/v1/x.zip", true)]
    [InlineData("https://objects.githubusercontent.com/x.zip", true)]
    [InlineData("https://evilgithub.com/x.zip", false)]
    [InlineData("https://github.com.evil.io/x.zip", false)]
    [InlineData("http://github.com/x.zip", false)]
    public void Updater_only_downloads_from_github(string url, bool ok) => Assert.Equal(ok, Updater.IsOfficialUrl(new Uri(url)));

    [Theory]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData(@"C:\x\OneDrive.exe"" & calc")]
    [InlineData(@"OneDrive.exe")]
    public void Game_session_only_reopens_sync_apps(string path) => Assert.False(GameSession.IsSyncApp(path));

    [Theory]
    [InlineData("2026-01-01T00:00:00Z", true)]
    [InlineData("2999-01-01T00:00:00Z", false)]
    [InlineData("calc", false)]
    public void Game_session_pause_restore_is_bounded(string value, bool ok) => Assert.Equal(ok, GameSession.IsSafePauseValue(value));

    [Theory]
    [InlineData(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", true)]
    [InlineData(@"HKLM\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder", true)]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip", false)]
    [InlineData(@"HKLM\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run\..\..\Policies", false)]
    public void Startup_undo_only_touches_startup_keys(string key, bool ok) => Assert.Equal(ok, StartupManager.IsApprovedKey(key));

    [Theory]
    // snapshots.json é editável sem admin: reverter o plano de energia rejeita tudo o que não seja só um GUID,
    // antes de chegar ao powercfg que corre como administrador (os casos válidos não se testam para não mudar o plano do PC)
    [InlineData("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c /output C:\\win.html")]
    [InlineData("calc")]
    [InlineData("")]
    public async Task Power_plan_revert_refuses_a_non_guid(string active)
    {
        var t = new PowerPlanTweak { Id = "x", Name = "x", Description = "x", Target = PowerPlanTweak.Balanced };
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => t.RevertAsync(new Dictionary<string, string?> { ["active"] = active }));
    }

    [Theory]
    [InlineData("CN=NVIDIA Corporation, OU=2008B9F, O=NVIDIA Corporation, L=Santa Clara, S=California, C=US", "NVIDIA Corporation", true)]
    [InlineData("CN=\"Advanced Micro Devices, Inc.\", O=\"Advanced Micro Devices, Inc.\", L=Santa Clara, C=US", "Advanced Micro Devices, Inc.", true)]
    [InlineData("CN=Advanced Micro Devices INC., O=Advanced Micro Devices INC., C=US", "Advanced Micro Devices, Inc.", true)]
    [InlineData("CN=Not NVIDIA Ltd, O=Not NVIDIA Ltd, C=GB", "NVIDIA Corporation", false)]
    [InlineData("CN=NVIDIA Corporation Fake, O=NVIDIA Corporation Fake, C=US", "NVIDIA Corporation", false)]
    [InlineData("CN=\"x, O=NVIDIA Corporation\", O=Evil Ltd, C=US", "NVIDIA Corporation", false)]
    [InlineData("CN=NVIDIA Corporation, C=US", "NVIDIA Corporation", false)]
    public void Driver_installer_signer_must_be_the_maker(string subject, string signer, bool ok) =>
        Assert.Equal(ok, DriverDownloads.SignerMatches(subject, signer));
}
