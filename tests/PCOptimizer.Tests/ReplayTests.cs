using PCOptimizer.Core.Monitoring;
using Xunit;

namespace PCOptimizer.Tests;

[Collection("loc")]
public class ReplayTests
{
    static readonly DateTime Start = new(2026, 10, 15, 21, 0, 0);

    /// <summary>2 min de jogo calmo a 140 FPS e 20 ms; "change" mexe nos segundos 60 a 65 (mais do que a janela da análise).</summary>
    static Replay Session(Func<ReplayPoint, ReplayPoint>? change = null) => new("Game", "game.exe", "1.1.1.1", Start,
        Enumerable.Range(0, 120).Select(i =>
        {
            var p = new ReplayPoint(new RecSample(Start.AddSeconds(i), 20, 8, 5, 60, 65, 20, new[] { "game 15%" }), 140);
            return change != null && i is >= 60 and <= 65 ? change(p) : p;
        }).ToList());

    [Fact]
    public void Calm_session_has_no_drops() => Assert.Empty(SessionReplay.FindDrops(Session()));

    [Fact]
    public void Fps_drop_is_found_once_and_explained()
    {
        var drops = SessionReplay.FindDrops(Session(p => p with
        {
            Fps = 40,
            Pc = p.Pc with { Cpu = 99, TopApps = new[] { "chrome 60%", "game 15%" } },
        }));
        var d = Assert.Single(drops); // 6 segundos maus seguidos = uma queda
        Assert.Equal(DropKind.Fps, d.Kind);
        Assert.Equal(Start.AddSeconds(60), d.Time);
        Assert.Contains(d.Why, o => o.Kind == ObservationKind.Cpu && o.Text.Contains("era chrome"));
    }

    [Fact]
    public void Lost_pings_are_a_ping_drop()
    {
        var d = Assert.Single(SessionReplay.FindDrops(Session(p => p with { Pc = p.Pc with { PingMs = null } })));
        Assert.Equal(DropKind.Ping, d.Kind);
        Assert.Equal(Start.AddSeconds(62), d.Time); // só ao 3.º ping perdido
    }

    [Fact]
    public void Start_of_session_without_baseline_is_not_a_drop()
    {
        var r = Session();
        var points = r.Points.ToList();
        points[3] = points[3] with { Fps = 10 }; // loading no arranque: ainda sem 10 s de base
        Assert.Empty(SessionReplay.FindDrops(r with { Points = points }));
    }

    [Fact]
    public void Save_and_load_round_trip_and_skip_short_sessions()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rigwise-replay-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("PCOPT_REPLAYS_DIR", dir);
        try
        {
            var r = Session();
            SessionReplay.Save(r);
            SessionReplay.Save(r with { Start = Start.AddHours(1), Points = r.Points.Take(10).ToList() });
            var loaded = Assert.Single(SessionReplay.LoadAll());
            Assert.Equal("Game", loaded.Game);
            Assert.Equal(120, loaded.Points.Count);
            Assert.Equal(140, loaded.Points[0].Fps);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PCOPT_REPLAYS_DIR", null);
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
