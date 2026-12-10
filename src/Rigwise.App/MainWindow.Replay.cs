using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Rigwise.Core.Benchmark;
using Rigwise.Core.Gaming;
using Rigwise.Core.Monitoring;
using Rigwise.Core.Util;

namespace Rigwise.App;

public sealed record ReplayDropVm(ReplayDrop Drop)
{
    public string TimeText => Drop.Time.ToString("HH:mm:ss");
    public string Title => Drop.Title;
    public string WhyText => string.Join("\n", Drop.Why.Select(o => "• " + o.Text));
}

/// <summary>FPS › Replay das sessões: grava cada jogo do início ao fim e mostra onde caiu e porquê.</summary>
public partial class MainWindow
{
    // shortcut: 4 h de jogo (~14 400 pontos) cabem bem em memória; acima disso deixa de juntar pontos
    const int MaxReplayPoints = 4 * 3600;

    /// <summary>Um recorder só do replay: o "Gravar um problema" pode ser parado à mão sem estragar a sessão.</summary>
    ProblemRecorder? _replayRec;
    readonly List<ReplayPoint> _replayPoints = new();
    /// <summary>FPS do último segundo; os frames chegam pela captura do <see cref="StartFps"/>.</summary>
    readonly FrameWindow _replayFps = new(1);
    DateTime _replayStart;
    List<Replay> _replays = new();
    Replay? _shownReplay;

    void StartReplay(RunningGame g)
    {
        StopReplay(null);
        if (!S.ReplayEnabled) return;
        lock (_replayPoints) _replayPoints.Clear();
        _replayStart = DateTime.Now;
        _replayRec = new ProblemRecorder();
        _replayRec.Sampled += s =>
        {
            // sem frames há 2 s (jogo minimizado ou sem medição de FPS): esse segundo fica sem FPS, não a 0
            var stale = Environment.TickCount64 - Interlocked.Read(ref _lastFrameTick) > 2000;
            var fps = stale ? null : _replayFps.Stats()?.AvgFps;
            lock (_replayPoints)
                if (_replayPoints.Count < MaxReplayPoints) _replayPoints.Add(new(s, fps));
        };
        _replayRec.Start(g.Game.Name, null);
    }

    /// <summary>Para a gravação e guarda a sessão (se o jogo for dado e durar pelo menos 1 min).</summary>
    void StopReplay(RunningGame? g)
    {
        if (_replayRec is null) return;
        _replayRec.Dispose();
        _replayRec = null;
        List<ReplayPoint> points;
        lock (_replayPoints) { points = _replayPoints.ToList(); _replayPoints.Clear(); }
        if (g is null || points.Count < SessionReplay.MinPoints) return;
        SessionReplay.Save(new Replay(g.Game.Name, g.Game.Exe, "1.1.1.1", _replayStart, points));
        if (ReplayList.ItemsSource != null) LoadReplays(); // senão carrega quando se abrir a aba FPS
    }

    // shortcut: lê as 30 sessões inteiras só para a lista; passar a um índice à parte se abrir a aba ficar lento
    void LoadReplays()
    {
        _replays = SessionReplay.LoadAll();
        ReplayList.Visibility = ReplayResult.Visibility = _replays.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReplayList.ItemsSource = _replays.Select(r => $"{r.Game} · {r.Start:dd/MM HH:mm} · {(r.End - r.Start).TotalMinutes:N0} min").ToList();
        if (_replays.Count > 0) ReplayList.SelectedIndex = 0;
    }

    void ReplayList_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ReplayList.SelectedIndex < 0 || ReplayList.SelectedIndex >= _replays.Count) return;
        var r = _shownReplay = _replays[ReplayList.SelectedIndex];
        var drops = SessionReplay.FindDrops(r);
        var fps = r.Points.Where(p => p.Fps.HasValue).Select(p => p.Fps!.Value).ToList();
        ReplayInfo.Text = (fps.Count > 0 ? Loc.T($"{fps.Average():N0} FPS médios. ") : Loc.T("Sem FPS nesta sessão (ativa a medição acima). ")) +
            (drops.Count == 0 ? Loc.T("Nenhuma queda: sessão estável.") : Loc.T($"{drops.Count} quedas. Passa o rato pelo gráfico para ver cada segundo."));
        ReplayDrops.ItemsSource = drops.Select(d => new ReplayDropVm(d)).ToList();
        Dispatcher.BeginInvoke(() => DrawReplay(r, drops), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    (double W, double H, DateTime T0, double Span) ReplayFrame(Replay r)
    {
        var w = ReplayChart.ActualWidth > 0 ? ReplayChart.ActualWidth : 600;
        var h = ReplayChart.ActualHeight > 0 ? ReplayChart.ActualHeight : 138;
        return (w, h, r.Start, Math.Max(1, (r.End - r.Start).TotalSeconds));
    }

    /// <summary>FPS (escala até ao máximo), ping (até ao maior, mín. 100 ms) e CPU em %, com uma linha vermelha em cada queda.</summary>
    void DrawReplay(Replay r, List<ReplayDrop> drops)
    {
        ReplayChart.Children.Clear();
        var p = r.Points;
        if (p.Count < 2) return;
        var (w, h, t0, span) = ReplayFrame(r);
        double X(DateTime t) => (t - t0).TotalSeconds / span * w;
        double Y(double pct) => h - 2 - (h - 4) * Math.Clamp(pct, 0, 100) / 100;
        var fpsMax = Math.Max(30, p.Max(x => x.Fps ?? 0));

        foreach (var d in drops)
        {
            var x = X(d.Time);
            ReplayChart.Children.Add(new Line { X1 = x, X2 = x, Y1 = 0, Y2 = h, Stroke = Palette.Critical, StrokeThickness = 1.5, Opacity = 0.8 });
        }

        void Plot(string color, double thickness, Func<ReplayPoint, double?> value)
        {
            var line = new Polyline { Stroke = (Brush)new BrushConverter().ConvertFromString(color)!, StrokeThickness = thickness, StrokeLineJoin = PenLineJoin.Round };
            // um ponto por píxel chega: 4 h de jogo seriam 14 400 pontos numa linha de 600 px
            var step = Math.Max(1, p.Count / (int)Math.Max(1, w));
            for (var i = 0; i < p.Count; i += step)
                if (value(p[i]) is double v) line.Points.Add(new Point(X(p[i].Pc.Time), Y(v)));
            if (line.Points.Count > 1) ReplayChart.Children.Add(line);
        }

        // só os FPS: três linhas em escalas diferentes pareciam ruído (ping e CPU ficam no texto ao passar o rato)
        Plot("#2878FF", 1.8, x => x.Fps is double f ? 100 * f / fpsMax : null);
        ReplayChart.Children.Add(new TextBlock { Text = $"{fpsMax:N0} FPS", FontSize = 10.5, Foreground = Palette.Muted, Margin = new Thickness(4, 0, 0, 0) });
        var zero = new TextBlock { Text = "0", FontSize = 10.5, Foreground = Palette.Muted, Margin = new Thickness(4, 0, 0, 0) };
        Canvas.SetBottom(zero, 0);
        ReplayChart.Children.Add(zero);
    }

    void ReplayChart_MouseMove(object sender, MouseEventArgs e)
    {
        if (_shownReplay is not { Points.Count: > 1 } r) return;
        var (w, _, t0, span) = ReplayFrame(r);
        var t = t0.AddSeconds(Math.Clamp(e.GetPosition(ReplayChart).X / w, 0, 1) * span);
        var pt = r.Points.MinBy(x => Math.Abs((x.Pc.Time - t).TotalSeconds))!;
        var s = pt.Pc;
        ReplayHover.Text = $"{s.Time:HH:mm:ss} · " +
            Loc.T($"FPS {(pt.Fps is double f ? f.ToString("N0") : "—")} · ping {(s.PingMs is int ms ? $"{ms} ms" : "—")} · CPU {s.Cpu:N0}% · disco {s.Disk:N0}%") +
            (s.GpuLoad is int g ? Loc.T($" · GPU {g}%") : "") + (s.GpuTempC is int c ? $" {c} °C" : "") +
            (s.TopApps.Count > 0 ? " · " + string.Join(", ", s.TopApps) : "");
    }

    void ReplayChart_MouseLeave(object sender, MouseEventArgs e) => ReplayHover.Text = " ";

    // desenhado com a largura de quando abriu: ao mudar o tamanho da janela volta a desenhar
    void ReplayChart_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_shownReplay is { } r && ReplayDrops.ItemsSource is IEnumerable<ReplayDropVm> vms) DrawReplay(r, vms.Select(v => v.Drop).ToList());
    }
}
