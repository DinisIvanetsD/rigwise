using Rigwise.Core.Monitoring;
using Xunit;

namespace Rigwise.Tests;

[Collection("loc")]
public class ProcessManagerTests
{
    static readonly DateTime T = new(2026, 12, 9, 10, 0, 0);
    static ProcessRaw Raw(int pid, string name, double cpuMs, long mb = 100, DateTime? started = null) =>
        new(pid, name, cpuMs, mb * 1048576, 10, $@"C:\Apps\{name}.exe", started ?? T);

    [Fact]
    public void Cpu_is_computed_per_pid_over_the_interval()
    {
        // 1000 ms de intervalo × 4 núcleos = 4000 ms de capacidade; 1000 ms de CPU = 25%
        var rows = ProcessManager.Diff(new[] { Raw(100, "game", 5000) }, new[] { Raw(100, "game", 6000) }, 1000, 4);
        Assert.Equal(25, rows[0].CpuPercent, 3);
        Assert.Equal(100, rows[0].MemoryMb, 3);
    }

    [Fact]
    public void Reused_pid_does_not_inherit_cpu()
    {
        var rows = ProcessManager.Diff(new[] { Raw(100, "old", 0) }, new[] { Raw(100, "new", 9000) }, 1000, 1);
        Assert.Equal(0, rows[0].CpuPercent);
        rows = ProcessManager.Diff(new[] { Raw(100, "a", 0, started: T) }, new[] { Raw(100, "a", 9000, started: T.AddSeconds(5)) }, 1000, 1);
        Assert.Equal(0, rows[0].CpuPercent);
    }

    [Fact]
    public void Garbage_values_are_clamped()
    {
        // CPU a descer (contador estranho) e memória negativa nunca dão valores impossíveis
        var rows = ProcessManager.Diff(new[] { Raw(7, "x", 9000) }, new[] { Raw(7, "x", 1000, mb: -5) }, 1000, 1);
        Assert.Equal(0, rows[0].CpuPercent);
        Assert.Equal(0, rows[0].MemoryMb);
        Assert.Equal(0, ProcessManager.Diff(Array.Empty<ProcessRaw>(), new[] { Raw(7, "x", 10) }, 0, 0)[0].CpuPercent);
    }

    [Fact]
    public void System_processes_cannot_be_ended()
    {
        var rows = ProcessManager.Diff(Array.Empty<ProcessRaw>(), new[] { Raw(600, "lsass", 0), Raw(4, "notepad", 0), Raw(900, "notepad", 0) }, 1000, 1);
        Assert.False(rows[0].CanEnd); // protegido
        Assert.False(rows[1].CanEnd); // PID do sistema
        Assert.True(rows[2].CanEnd);
        Assert.Throws<InvalidOperationException>(() => ProcessManager.End(rows[0]));
    }

    [Fact]
    public void Query_filters_and_sorts()
    {
        var rows = new List<ProcessRow>
        {
            new(1, "chrome", 5, 900, 1, @"C:\Chrome\chrome.exe", null, false),
            new(2, "Discord", 30, 300, 1, null, null, false),
            new(3, "code", 1, 1200, 1, @"C:\VS\code.exe", null, false),
        };
        Assert.Equal(new[] { 2, 1, 3 }, ProcessManager.Query(rows, null, ProcessSort.Cpu).Select(r => r.Pid));
        Assert.Equal(new[] { 3, 1, 2 }, ProcessManager.Query(rows, "", ProcessSort.Memory).Select(r => r.Pid));
        Assert.Equal(new[] { 1, 3, 2 }, ProcessManager.Query(rows, " ", ProcessSort.Name).Select(r => r.Pid));
        Assert.Equal(new[] { 2 }, ProcessManager.Query(rows, "disc", ProcessSort.Cpu).Select(r => r.Pid));
        Assert.Equal(new[] { 3 }, ProcessManager.Query(rows, @"\vs\", ProcessSort.Cpu).Select(r => r.Pid));
        Assert.Equal(new[] { 1 }, ProcessManager.Query(rows, "1", ProcessSort.Cpu).Select(r => r.Pid));
    }

    [Fact]
    public async Task Snapshot_honours_cancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProcessManager.SnapshotAsync(TimeSpan.FromSeconds(1), cts.Token));
    }

    [Fact]
    public void Take_reads_this_machine_without_throwing() =>
        Assert.Contains(ProcessManager.Take(), p => p.Pid == Environment.ProcessId);

    [Fact]
    public void Sync_reuses_the_existing_cards()
    {
        static ProcessRow Row(int pid, double cpu) => new(pid, "p" + pid, cpu, 100, 1, null, T, false);
        var view = new System.Collections.ObjectModel.ObservableCollection<Rigwise.App.ProcessRowVm>();
        Rigwise.App.ProcessRowVm.Sync(view, new[] { Row(100, 1), Row(200, 2) });
        var first = view[0];
        var raised = 0;
        first.PropertyChanged += (_, _) => raised++;

        Rigwise.App.ProcessRowVm.Sync(view, new[] { Row(300, 9), Row(100, 1), Row(200, 2) });
        Assert.Same(first, view[0]);
        Assert.Equal(1, raised);
        Assert.Equal(new[] { 300, 100, 200 }, view.Select(v => v.Row.Pid));

        Rigwise.App.ProcessRowVm.Sync(view, new[] { Row(300, 9) });
        Assert.Equal(300, Assert.Single(view).Row.Pid);
        Assert.Equal(1, raised); // linha igual: não redesenha
    }
}
