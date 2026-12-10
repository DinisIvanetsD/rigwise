using Rigwise.Core.Storage;
using Rigwise.Core.Util;
using Xunit;

namespace Rigwise.Tests;

[Collection("loc")]
public class BackupScheduleTests
{
    [Fact]
    public void Last_run_text_uses_the_backup_exit_codes()
    {
        var at = new DateTime(2026, 12, 6, 3, 0, 0);
        BackupScheduleInfo I(int? code, DateTime? last = null) => new(true, true, null, last ?? at, code);
        Assert.Equal("", BackupSchedule.LastRunText(I(0x41303)));            // ainda não correu
        Assert.Equal("", BackupSchedule.LastRunText(I(0, DateTime.MinValue) with { LastRun = null }));
        Assert.Contains("✓", BackupSchedule.LastRunText(I(0)));
        Assert.Contains("error.log", BackupSchedule.LastRunText(I(1)));
        Assert.Contains("-2147", BackupSchedule.LastRunText(I(-2147024894))); // código do Windows: mostrado tal como vem
    }

    [Fact]
    public void Daily_task_runs_the_app_with_backup_flag()
    {
        var a = BackupSchedule.BuildCreateArgs(@"C:\Program Files\Rigwise\Rigwise.exe", BackupFrequency.Daily, DayOfWeek.Monday, new TimeOnly(21, 5));
        Assert.Equal(@"/create /tn ""\Rigwise\Backup"" /tr ""\""C:\Program Files\Rigwise\Rigwise.exe\"" --backup"" /sc DAILY /st 21:05 /f", a);
    }

    [Fact]
    public void Weekly_task_has_the_day() =>
        Assert.Contains("/sc WEEKLY /d SUN /st 09:00",
            BackupSchedule.BuildCreateArgs(@"C:\R\Rigwise.exe", BackupFrequency.Weekly, DayOfWeek.Sunday, new TimeOnly(9, 0)));

    [Theory]
    [InlineData("")]
    [InlineData("Rigwise.exe")]                          // relativo
    [InlineData(@"C:\R\Rigwise.exe"" & calc & """)]     // aspas
    [InlineData(@"C:\R\script.ps1")]
    [InlineData("C:\\R\nx.exe")]
    public void Odd_paths_are_refused(string exe) =>
        Assert.Throws<InvalidOperationException>(() => BackupSchedule.BuildCreateArgs(exe, BackupFrequency.Daily, DayOfWeek.Monday, new TimeOnly(1, 0)));

    [Fact]
    public void Parses_task_info()
    {
        var i = BackupSchedule.Parse("""{"exists":true,"enabled":true,"next":"2026-12-10T21:00:00.0000000Z","last":null,"result":267011}""")!;
        Assert.True(i.Exists);
        Assert.True(i.Enabled);
        Assert.NotNull(i.NextRun);
        Assert.Null(i.LastRun);
        Assert.Equal(267011, i.LastResult);
        Assert.False(BackupSchedule.Parse("""{"exists":false}""")!.Exists);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("lixo")]
    [InlineData("[]")]
    [InlineData("""{"enabled":true}""")]
    public void Garbage_is_unknown(string? json) => Assert.Null(BackupSchedule.Parse(json));

    [Fact]
    public async Task Undo_only_deletes_the_apps_own_task()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => BackupSchedule.UndoAsync(new Dictionary<string, string> { ["task"] = @"\Microsoft\Windows\Defrag\ScheduledDefrag" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => BackupSchedule.UndoAsync(new Dictionary<string, string>()));
    }

    [Fact]
    public void Overdue_only_when_scheduled_and_late()
    {
        var now = new DateTime(2026, 12, 9, 12, 0, 0);
        Assert.False(BackupSchedule.IsOverdue(now.AddDays(-30), null, now));
        Assert.False(BackupSchedule.IsOverdue(now.AddDays(-1), BackupFrequency.Daily, now));
        Assert.True(BackupSchedule.IsOverdue(now.AddDays(-3), BackupFrequency.Daily, now));
        Assert.False(BackupSchedule.IsOverdue(now.AddDays(-7), BackupFrequency.Weekly, now));
        Assert.True(BackupSchedule.IsOverdue(null, BackupFrequency.Weekly, now));
    }

    [Fact]
    public void Scheduled_run_without_destination_does_nothing() =>
        Assert.Null(BackupSchedule.RunScheduled(new Rigwise.Core.Settings.AppSettings { BackupDestination = null }));
}

[Collection("history")]
public class BackupScheduleSimulationTests
{
    [Fact]
    public async Task Create_goes_through_the_simulation_guard()
    {
        Simulation.Enabled = true;
        try { await Assert.ThrowsAsync<SimulatedException>(() => BackupSchedule.CreateAsync(BackupFrequency.Daily, DayOfWeek.Monday, new TimeOnly(20, 0))); }
        finally { Simulation.Enabled = false; }
    }
}
