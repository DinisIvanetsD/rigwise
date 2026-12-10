using System.Globalization;
using System.Text;
using System.Text.Json;
using Rigwise.Core.Hardware;
using Rigwise.Core.Util;

namespace Rigwise.Core.Monitoring;

/// <summary>Um ponto por minuto. Null = não deu para medir (nunca um valor por defeito).</summary>
public sealed record MetricSample(DateTime When, double? Cpu, double? RamPercent, double? GpuLoad, int? GpuTempC, double? SystemDriveFreeGb);

public enum MetricRange { Day, Week, Month }

/// <param name="Avg">null quando não há nenhuma leitura no intervalo.</param>
public sealed record MetricStat(double? Avg, double? Max);

/// <summary>Média de um bloco de tempo (1 h no dia, 6 h na semana, 1 dia no mês). Null = sem dados nesse bloco.</summary>
public sealed record MetricBucket(DateTime Start, double? Cpu, double? Ram, double? Gpu, int? GpuTempMax);

public sealed record MetricSummary(int Samples, DateTime? From, DateTime? To, MetricStat Cpu, MetricStat Ram, MetricStat Gpu,
    MetricStat GpuTemp, double? DriveFreeGb, double? DriveFreeChangeGb, IReadOnlyList<MetricBucket> Buckets);

/// <summary>
/// Desempenho a longo prazo (24 h / 7 dias / 30 dias). Guarda em JSON Lines, um ficheiro por dia
/// (<c>metrics/2026-12-09.jsonl</c>), e apaga os mais antigos do que <see cref="RetentionDays"/>.
/// Complementa o <see cref="ProblemRecorder"/> (90 s ao segundo) e o <see cref="Benchmark.PcMetrics"/> (antes/depois).
/// </summary>
public static class MetricsLog
{
    public const int RetentionDays = 30;

    /// <summary>RIGWISE_METRICS_DIR permite testar sem mexer nos dados verdadeiros.</summary>
    public static string Folder => Environment.GetEnvironmentVariable("RIGWISE_METRICS_DIR") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rigwise", "metrics");

    static readonly object Gate = new();
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static TimeSpan SpanOf(MetricRange r) => r switch
    {
        MetricRange.Day => TimeSpan.FromDays(1),
        MetricRange.Week => TimeSpan.FromDays(7),
        _ => TimeSpan.FromDays(RetentionDays),
    };

    public static TimeSpan BucketOf(MetricRange r) => r switch
    {
        MetricRange.Day => TimeSpan.FromHours(1),
        MetricRange.Week => TimeSpan.FromHours(6),
        _ => TimeSpan.FromDays(1),
    };

    static string FileFor(DateTime day) => Path.Combine(Folder, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".jsonl");

    /// <summary>Mede o PC agora (CPU desde a última chamada do <paramref name="cpu"/>, RAM, GPU em cache, espaço livre do disco do Windows).</summary>
    public static async Task<MetricSample> TakeAsync(CpuSampler cpu, CancellationToken ct = default)
    {
        double? gpuLoad = null; int? gpuTemp = null;
        try
        {
            var g = await GpuMonitor.Shared.GetAsync(TimeSpan.FromSeconds(30), ct);
            gpuLoad = g.Load;
            gpuTemp = g.Primary?.TempC;
        }
        catch (OperationCanceledException) { throw; }
        catch { /* sem GPU legível: fica null */ }
        double? free = null;
        try { free = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!).AvailableFreeSpace / 1073741824.0; } catch { }
        var mem = SystemInfo.GetMemory();
        return new MetricSample(DateTime.Now, cpu.Sample(), mem.TotalBytes == 0 ? null : mem.LoadPercent, gpuLoad, gpuTemp, free);
    }

    public static string ToLine(MetricSample s) => JsonSerializer.Serialize(s, Json);

    /// <summary>Lê uma linha. Lixo ou valores impossíveis → null (a linha é ignorada, as outras continuam).</summary>
    public static MetricSample? ParseLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try
        {
            var s = JsonSerializer.Deserialize<MetricSample>(line, Json);
            if (s is null || s.When == default) return null;
            return s with
            {
                Cpu = Pct(s.Cpu), RamPercent = Pct(s.RamPercent), GpuLoad = Pct(s.GpuLoad),
                GpuTempC = s.GpuTempC is >= 1 and <= 130 ? s.GpuTempC : null,
                SystemDriveFreeGb = s.SystemDriveFreeGb is >= 0 and < 1_000_000 ? s.SystemDriveFreeGb : null,
            };
        }
        catch (JsonException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    static double? Pct(double? v) => v is >= 0 and <= 100 && !double.IsNaN(v.Value) ? v : null;

    public static void Append(MetricSample s)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(FileFor(s.When), ToLine(s) + "\n");
        }
    }

    /// <summary>Apaga os ficheiros com mais de <see cref="RetentionDays"/> dias. Só toca em ficheiros "aaaa-mm-dd.jsonl". Devolve quantos apagou.</summary>
    public static int Prune(DateTime now)
    {
        if (!Directory.Exists(Folder)) return 0;
        var limit = now.Date.AddDays(-RetentionDays);
        var n = 0;
        lock (Gate)
            foreach (var f in Directory.GetFiles(Folder, "*.jsonl"))
                if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                    && day < limit)
                    try { File.Delete(f); n++; } catch { /* aberto por outro processo: fica para a próxima */ }
        return n;
    }

    /// <summary>Lê as amostras do intervalo que acaba em <paramref name="now"/>, por ordem.</summary>
    public static List<MetricSample> Load(MetricRange range, DateTime now, CancellationToken ct = default)
    {
        var from = now - SpanOf(range);
        var list = new List<MetricSample>();
        for (var day = from.Date; day <= now.Date; day = day.AddDays(1))
        {
            ct.ThrowIfCancellationRequested();
            var path = FileFor(day);
            if (!File.Exists(path)) continue;
            string[] lines;
            try { lock (Gate) lines = File.ReadAllLines(path); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            foreach (var l in lines)
                if (ParseLine(l) is { } s && s.When >= from && s.When <= now) list.Add(s);
        }
        list.Sort((a, b) => a.When.CompareTo(b.When));
        return list;
    }

    /// <summary>Resumo e gráfico (puro: os testes passam amostras sem o PC).</summary>
    public static MetricSummary Summarize(IReadOnlyList<MetricSample> s, MetricRange range, DateTime now)
    {
        var bucket = BucketOf(range);
        var start = now - SpanOf(range);
        var count = (int)Math.Ceiling(SpanOf(range) / bucket);
        var buckets = new List<MetricBucket>(count);
        for (var i = 0; i < count; i++)
        {
            var b0 = start + bucket * i;
            var b1 = b0 + bucket;
            var inB = s.Where(x => x.When >= b0 && x.When < b1).ToList();
            buckets.Add(new MetricBucket(b0, Avg(inB.Select(x => x.Cpu)), Avg(inB.Select(x => x.RamPercent)),
                Avg(inB.Select(x => x.GpuLoad)), inB.Max(x => x.GpuTempC)));
        }
        var drive = s.Where(x => x.SystemDriveFreeGb != null).ToList();
        return new MetricSummary(s.Count, s.Count == 0 ? null : s[0].When, s.Count == 0 ? null : s[^1].When,
            Stat(s.Select(x => x.Cpu)), Stat(s.Select(x => x.RamPercent)), Stat(s.Select(x => x.GpuLoad)),
            Stat(s.Select(x => (double?)x.GpuTempC)),
            drive.Count == 0 ? null : drive[^1].SystemDriveFreeGb,
            drive.Count < 2 ? null : drive[^1].SystemDriveFreeGb - drive[0].SystemDriveFreeGb,
            buckets);
    }

    static double? Avg(IEnumerable<double?> v)
    {
        var l = v.Where(x => x != null).Select(x => x!.Value).ToList();
        return l.Count == 0 ? null : l.Average();
    }

    static MetricStat Stat(IEnumerable<double?> v)
    {
        var l = v.Where(x => x != null).Select(x => x!.Value).ToList();
        return l.Count == 0 ? new MetricStat(null, null) : new MetricStat(l.Average(), l.Max());
    }

    /// <summary>CSV (ponto decimal, vírgula a separar) para abrir no Excel/LibreOffice. Vazio = célula sem leitura.</summary>
    public static string ToCsv(IEnumerable<MetricSample> samples)
    {
        var sb = new StringBuilder("when,cpu_percent,ram_percent,gpu_percent,gpu_temp_c,system_drive_free_gb\n");
        static string F(double? v) => v?.ToString("0.#", CultureInfo.InvariantCulture) ?? "";
        foreach (var s in samples)
            sb.Append(s.When.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
              .Append(F(s.Cpu)).Append(',').Append(F(s.RamPercent)).Append(',').Append(F(s.GpuLoad)).Append(',')
              .Append(s.GpuTempC?.ToString(CultureInfo.InvariantCulture) ?? "").Append(',').Append(F(s.SystemDriveFreeGb)).Append('\n');
        return sb.ToString();
    }
}
