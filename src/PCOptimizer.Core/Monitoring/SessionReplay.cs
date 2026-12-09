using System.Text.Json;
using PCOptimizer.Core.Util;

namespace PCOptimizer.Core.Monitoring;

/// <summary>Um segundo de jogo: o PC (do <see cref="ProblemRecorder"/>) e os FPS desse segundo (null = sem medição).</summary>
public sealed record ReplayPoint(RecSample Pc, double? Fps);

/// <summary>Uma sessão de jogo inteira, segundo a segundo.</summary>
public sealed record Replay(string Game, string Exe, string PingTarget, DateTime Start, IReadOnlyList<ReplayPoint> Points)
{
    public DateTime End => Points.Count > 0 ? Points[^1].Pc.Time : Start;
}

public enum DropKind { Fps, Ping }

/// <summary>Um momento mau da sessão e o que o <see cref="RecordingAnalyzer"/> viu à volta dele.</summary>
public sealed record ReplayDrop(DateTime Time, DropKind Kind, string Title, IReadOnlyList<Observation> Why);

/// <summary>
/// Replay das sessões de jogo: guarda cada sessão e encontra sozinho as quedas de FPS e os picos de ping.
/// As quedas calculam-se ao abrir (não se guardam), para melhorias na análise valerem também para sessões antigas.
/// </summary>
public static class SessionReplay
{
    /// <summary>Uma sessão com menos do que isto não se guarda (abrir e fechar um jogo não é uma sessão).</summary>
    public const int MinPoints = 60;
    const int Keep = 30, Baseline = 30, MinBaseline = 10, MaxDrops = 50;
    static readonly TimeSpan Gap = TimeSpan.FromSeconds(15);

    /// <summary>PCOPT_REPLAYS_DIR permite testar sem mexer nas sessões verdadeiras.</summary>
    public static string Folder => Environment.GetEnvironmentVariable("PCOPT_REPLAYS_DIR") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCOptimizer", "replays");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static void Save(Replay r)
    {
        if (r.Points.Count < MinPoints) return;
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, $"{r.Start:yyyyMMdd-HHmmss}.json"), JsonSerializer.Serialize(r, Json));
            foreach (var old in new DirectoryInfo(Folder).GetFiles("*.json").OrderByDescending(f => f.Name).Skip(Keep)) old.Delete();
        }
        catch { }
    }

    public static List<Replay> LoadAll()
    {
        var list = new List<Replay>();
        if (!Directory.Exists(Folder)) return list;
        foreach (var f in new DirectoryInfo(Folder).GetFiles("*.json").OrderByDescending(f => f.Name))
            try { if (JsonSerializer.Deserialize<Replay>(File.ReadAllText(f.FullName)) is { Points: not null } r) list.Add(r); }
            catch { }
        return list;
    }

    /// <summary>
    /// Queda de FPS: abaixo de 60% da mediana dos 30 s anteriores. Ping: 3 perdidos seguidos ou +60 ms acima da mediana.
    /// Quedas a menos de 15 s da anterior contam como a mesma.
    /// </summary>
    public static List<ReplayDrop> FindDrops(Replay r)
    {
        var p = r.Points;
        var drops = new List<ReplayDrop>();
        var last = DateTime.MinValue;
        var lostRun = 0;
        for (var i = 0; i < p.Count && drops.Count < MaxDrops; i++)
        {
            var pc = p[i].Pc;
            lostRun = pc.PingMs is null ? lostRun + 1 : 0;
            if (pc.Time - last < Gap) continue;

            var from = Math.Max(0, i - Baseline);
            var fpsBase = Median(p.Skip(from).Take(i - from).Where(x => x.Fps.HasValue).Select(x => x.Fps!.Value));
            var pingBase = Median(p.Skip(from).Take(i - from).Where(x => x.Pc.PingMs.HasValue).Select(x => (double)x.Pc.PingMs!.Value));

            string? title = null;
            var kind = DropKind.Fps;
            if (fpsBase is >= 20 && p[i].Fps is double fps && fps < 0.6 * fpsBase)
                title = Loc.T($"FPS caiu de {fpsBase:N0} para {fps:N0}");
            else if (pingBase is not null && lostRun >= 3)
                (title, kind) = (Loc.T("Ligação perdida (pings sem resposta)"), DropKind.Ping);
            else if (pingBase is double pb2 && pc.PingMs is int ping && ping >= pb2 + 60)
                (title, kind) = (Loc.T($"Ping subiu de {pb2:N0} para {ping} ms"), DropKind.Ping);
            if (title is null) continue;

            var around = p.Select(x => x.Pc).Where(s => s.Time >= pc.Time - ProblemRecorder.Before && s.Time <= pc.Time + ProblemRecorder.After).ToList();
            drops.Add(new(pc.Time, kind, title, RecordingAnalyzer.Analyze(new Recording(pc.Time, r.Game, r.PingTarget, around))));
            last = pc.Time;
        }
        return drops;
    }

    /// <summary>Null com menos de 10 valores: sem base não há "queda".</summary>
    static double? Median(IEnumerable<double> v)
    {
        var a = v.OrderBy(x => x).ToArray();
        return a.Length < MinBaseline ? null : a[a.Length / 2];
    }
}
