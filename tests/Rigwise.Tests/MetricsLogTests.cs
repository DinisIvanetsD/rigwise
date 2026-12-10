using Rigwise.Core.Monitoring;
using Xunit;

namespace Rigwise.Tests;

[CollectionDefinition("metrics", DisableParallelization = true)]
public class MetricsCollection { }

[Collection("metrics")] // usa RIGWISE_METRICS_DIR
public class MetricsLogTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"metrics-{Guid.NewGuid():N}");
    public MetricsLogTests() => Environment.SetEnvironmentVariable("RIGWISE_METRICS_DIR", _dir);
    public void Dispose() { Environment.SetEnvironmentVariable("RIGWISE_METRICS_DIR", null); if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0);
    static MetricSample S(DateTime t, double? cpu = 50, double? ram = 40, int? temp = null, double? free = 100) =>
        new(t, cpu, ram, null, temp, free);

    [Fact]
    public void Append_then_load_round_trips_and_filters_by_range()
    {
        MetricsLog.Append(S(Now.AddHours(-2), cpu: 10));
        MetricsLog.Append(S(Now.AddDays(-3), cpu: 90));
        var day = MetricsLog.Load(MetricRange.Day, Now);
        var week = MetricsLog.Load(MetricRange.Week, Now);
        Assert.Single(day);
        Assert.Equal(10, day[0].Cpu);
        Assert.Equal(2, week.Count);
        Assert.True(week[0].When < week[1].When); // por ordem
    }

    [Fact]
    public void Garbage_lines_are_skipped_not_fatal()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "2026-12-09.jsonl"),
            "isto não é json\n{\"When\":\"2026-12-09T11:00:00\",\"Cpu\":250,\"RamPercent\":30}\n\n" + MetricsLog.ToLine(S(Now.AddMinutes(-5))) + "\n{\"Cpu\":");
        var all = MetricsLog.Load(MetricRange.Day, Now);
        Assert.Equal(2, all.Count);
        Assert.Null(all[0].Cpu);            // 250% é impossível: fica sem leitura, não inventa
        Assert.Equal(30, all[0].RamPercent);
    }

    [Fact]
    public void Prune_deletes_only_old_dated_files()
    {
        Directory.CreateDirectory(_dir);
        foreach (var n in new[] { "2026-10-01.jsonl", "2026-12-01.jsonl", "notas.jsonl" })
            File.WriteAllText(Path.Combine(_dir, n), "");
        Assert.Equal(1, MetricsLog.Prune(Now));
        Assert.False(File.Exists(Path.Combine(_dir, "2026-10-01.jsonl")));
        Assert.True(File.Exists(Path.Combine(_dir, "2026-12-01.jsonl")));
        Assert.True(File.Exists(Path.Combine(_dir, "notas.jsonl")));
    }

    [Fact]
    public void Prune_without_folder_is_zero() => Assert.Equal(0, MetricsLog.Prune(Now));

    [Fact]
    public void Summary_of_nothing_has_no_values()
    {
        var s = MetricsLog.Summarize(Array.Empty<MetricSample>(), MetricRange.Day, Now);
        Assert.Equal(0, s.Samples);
        Assert.Null(s.Cpu.Avg);
        Assert.Null(s.DriveFreeGb);
        Assert.Equal(24, s.Buckets.Count);
        Assert.All(s.Buckets, b => Assert.Null(b.Cpu));
    }

    [Fact]
    public void Summary_averages_and_ignores_missing_readings()
    {
        var s = MetricsLog.Summarize(new[]
        {
            S(Now.AddMinutes(-30), cpu: 20, temp: 60, free: 100),
            S(Now.AddMinutes(-20), cpu: null, temp: 80, free: 98),
            S(Now.AddMinutes(-10), cpu: 60, temp: null, free: 95),
        }, MetricRange.Day, Now);
        Assert.Equal(40, s.Cpu.Avg);
        Assert.Equal(60, s.Cpu.Max);
        Assert.Equal(80, s.GpuTemp.Max);
        Assert.Null(s.Gpu.Avg);
        Assert.Equal(-5, s.DriveFreeChangeGb);
        Assert.Equal(40, s.Buckets[^1].Cpu);
        Assert.Equal(80, s.Buckets[^1].GpuTempMax);
    }

    [Theory]
    [InlineData(MetricRange.Week, 28)]
    [InlineData(MetricRange.Month, 30)]
    public void Bucket_counts(MetricRange r, int n) =>
        Assert.Equal(n, MetricsLog.Summarize(Array.Empty<MetricSample>(), r, Now).Buckets.Count);

    [Fact]
    public void Csv_uses_invariant_culture_and_blank_for_missing()
    {
        var csv = MetricsLog.ToCsv(new[] { new MetricSample(Now, 12.5, null, null, 70, 1.5) });
        Assert.Contains("2026-12-09 12:00:00,12.5,,,70,1.5", csv);
        Assert.StartsWith("when,", csv);
    }

    [Fact]
    public void Load_honours_cancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => MetricsLog.Load(MetricRange.Month, Now, cts.Token));
    }
}
