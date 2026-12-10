using Rigwise.Core.Maintenance;
using Rigwise.Core.Settings;
using Xunit;

namespace Rigwise.Tests;

[Collection("history")] // usa RIGWISE_SETTINGS_FILE, como os MaintenanceTests
public class NotificationCenterTests : IDisposable
{
    readonly string _settings = Path.Combine(Path.GetTempPath(), $"notify-settings-{Guid.NewGuid():N}.json");
    readonly string _log = Path.Combine(Path.GetTempPath(), $"notify-log-{Guid.NewGuid():N}.json");

    public NotificationCenterTests()
    {
        Environment.SetEnvironmentVariable("RIGWISE_SETTINGS_FILE", _settings);
        Environment.SetEnvironmentVariable("RIGWISE_NOTIFY_FILE", _log);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("RIGWISE_SETTINGS_FILE", null);
        Environment.SetEnvironmentVariable("RIGWISE_NOTIFY_FILE", null);
        foreach (var f in new[] { _settings, _log, _log + ".bad", _settings + ".bad" }) File.Delete(f);
    }

    static readonly DateTime Day = new(2026, 12, 9, 15, 0, 0);
    static readonly TimeSpan Week = TimeSpan.FromDays(7);

    [Fact]
    public void Shows_by_default()
    {
        var s = new AppSettings();
        Assert.Equal(NotifyDecision.Show, NotificationCenter.Decide(s, NotifyCategory.Security, false, "k", Week, false, Day));
    }

    [Fact]
    public void Muted_category_and_disabled_notifications_win()
    {
        var s = new AppSettings { MutedNotifyCategories = { NotifyCategory.Backup } };
        Assert.Equal(NotifyDecision.Muted, NotificationCenter.Decide(s, NotifyCategory.Backup, true, null, Week, false, Day));
        s.Notifications = false;
        Assert.Equal(NotifyDecision.Disabled, NotificationCenter.Decide(s, NotifyCategory.Crash, true, null, Week, false, Day));
    }

    [Fact]
    public void Same_key_is_not_repeated_within_cooldown()
    {
        var s = new AppSettings();
        s.NotifiedAt["k"] = Day.AddDays(-2);
        Assert.Equal(NotifyDecision.Duplicate, NotificationCenter.Decide(s, NotifyCategory.General, false, "k", Week, false, Day));
        Assert.Equal(NotifyDecision.Show, NotificationCenter.Decide(s, NotifyCategory.General, false, "k", TimeSpan.FromDays(1), false, Day));
    }

    [Fact]
    public void Gaming_holds_even_important_ones()
    {
        var s = new AppSettings();
        Assert.Equal(NotifyDecision.Gaming, NotificationCenter.Decide(s, NotifyCategory.Crash, true, null, Week, true, Day));
        s.QuietWhileGaming = false;
        Assert.Equal(NotifyDecision.Show, NotificationCenter.Decide(s, NotifyCategory.Crash, true, null, Week, true, Day));
    }

    [Fact]
    public void Quiet_hours_hold_normal_but_not_important()
    {
        var s = new AppSettings { QuietHours = true, QuietFrom = 23, QuietTo = 8 };
        var night = new DateTime(2026, 12, 9, 2, 0, 0);
        Assert.Equal(NotifyDecision.QuietHours, NotificationCenter.Decide(s, NotifyCategory.AppUpdate, false, null, Week, false, night));
        Assert.Equal(NotifyDecision.Show, NotificationCenter.Decide(s, NotifyCategory.Crash, true, null, Week, false, night));
        Assert.Equal(NotifyDecision.Show, NotificationCenter.Decide(s, NotifyCategory.AppUpdate, false, null, Week, false, Day));
    }

    [Theory]
    [InlineData(23, 8, 23, true)]
    [InlineData(23, 8, 7, true)]
    [InlineData(23, 8, 8, false)]
    [InlineData(23, 8, 12, false)]
    [InlineData(13, 15, 14, true)]
    [InlineData(5, 5, 5, false)]     // iguais = desligado
    [InlineData(-9, 99, 3, true)]    // lixo nas definições: limita a 0–23
    public void Quiet_hours_across_midnight(int from, int to, int hour, bool quiet) =>
        Assert.Equal(quiet, NotificationCenter.InQuietHours(new DateTime(2026, 1, 1, hour, 30, 0), from, to));

    [Fact]
    public void Submit_logs_newest_first_and_marks_the_key()
    {
        var s = new AppSettings();
        Assert.Equal(NotifyDecision.Show, NotificationCenter.Submit(s, NotifyCategory.Security, "A", "a", "security", false, "sec:x", Week, false, Day));
        Assert.Equal(NotifyDecision.Gaming, NotificationCenter.Submit(s, NotifyCategory.Security, "B", "b", "security", false, null, Week, true, Day.AddMinutes(1)));
        Assert.Equal(NotifyDecision.Duplicate, NotificationCenter.Submit(s, NotifyCategory.Security, "A", "a", "security", false, "sec:x", Week, false, Day.AddHours(1)));
        var log = NotificationCenter.Load();
        Assert.Equal(new[] { "B", "A" }, log.Select(e => e.Title));
        Assert.Equal(Day, s.NotifiedAt["sec:x"]);
    }

    [Fact]
    public void Log_is_capped()
    {
        var s = new AppSettings();
        for (var i = 0; i < NotificationCenter.MaxEntries + 5; i++)
            NotificationCenter.Submit(s, NotifyCategory.General, $"n{i}", "", "home", false, null, Week, false, Day);
        Assert.Equal(NotificationCenter.MaxEntries, NotificationCenter.Load().Count);
    }

    [Fact]
    public void Saving_keeps_a_newer_backup_time_written_by_the_scheduled_task()
    {
        new AppSettings { LastBackup = Day }.Save();              // a tarefa --backup, noutro processo
        var app = new AppSettings { LastBackup = Day.AddDays(-3) }; // a app aberta, com a hora antiga
        app.Save();
        Assert.Equal(Day, AppSettings.LastBackupOnDisk());
        Assert.Equal(Day, app.LastBackup);
    }

    [Fact]
    public void Corrupt_log_is_set_aside_not_fatal()
    {
        File.WriteAllText(_log, "{ isto não é uma lista");
        Assert.Empty(NotificationCenter.Load());
        NotificationCenter.Submit(new AppSettings(), NotifyCategory.General, "x", "", "home", false, null, Week, false, Day);
        Assert.Single(NotificationCenter.Load());
    }
}
