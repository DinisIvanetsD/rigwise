using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Rigwise.Core.Monitoring;
using Rigwise.Core.Util;

namespace Rigwise.App;

/// <summary>Uma barra do gráfico de desempenho. Height em píxeis (0–100); sem dados → barra vazia e "—" na dica.</summary>
public sealed record MetricBarVm(double Height, string Tip, double Opacity);

/// <summary>Desempenho a longo prazo: um ponto por minuto enquanto a app corre; 24 h / 7 dias / 30 dias.</summary>
public partial class MainWindow
{
    DispatcherTimer? _metricsTimer;
    readonly CpuSampler _metricsCpu = new();
    MetricRange _analyticsRange = MetricRange.Day;
    bool _analyticsBusy;
    CancellationTokenSource? _analyticsCts;

    /// <summary>Começa a registar (chamado no arranque). Apaga logo os dias com mais de 30 dias.</summary>
    void StartMetricsLog()
    {
        if (ScreenshotMode || _metricsTimer != null) return;
        _ = Task.Run(() => { try { MetricsLog.Prune(DateTime.Now); } catch (Exception ex) { App.Log(ex); } });
        _metricsTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        var lastPrune = DateTime.Today;
        _metricsTimer.Tick += async (_, _) =>
        {
            try
            {
                var s = await MetricsLog.TakeAsync(_metricsCpu);
                await Task.Run(() =>
                {
                    MetricsLog.Append(s);
                    if (DateTime.Today != lastPrune) { lastPrune = DateTime.Today; MetricsLog.Prune(DateTime.Now); }
                });
            }
            catch (Exception ex) { App.Log(ex); }
        };
        _metricsTimer.Start();
    }

    async Task LoadAnalyticsAsync()
    {
        if (_analyticsBusy) return;
        _analyticsBusy = true;
        _analyticsCts = new CancellationTokenSource();
        AnalyticsSummary.Text = Loc.T("A carregar…");
        AnalyticsExportButton.IsEnabled = false;
        try
        {
            var now = DateTime.Now;
            var range = _analyticsRange;
            var ct = _analyticsCts.Token;
            var samples = await Task.Run(() => MetricsLog.Load(range, now, ct), ct);
            var sum = MetricsLog.Summarize(samples, range, now);
            AnalyticsExportButton.IsEnabled = samples.Count > 0;
            AnalyticsBars.ItemsSource = sum.Buckets.Select(b => new MetricBarVm(
                b.Cpu is double c ? Math.Max(2, c) : 0,
                $"{b.Start:dd/MM HH:mm} · CPU {Pct(b.Cpu)} · RAM {Pct(b.Ram)} · GPU {Pct(b.Gpu)}",
                b.Cpu is null ? 0.15 : 1)).ToList();
            if (sum.Samples == 0)
            {
                AnalyticsSummary.Text = Loc.T("Ainda não há dados neste período.");
                AnalyticsStats.Text = Loc.T("A app regista um ponto por minuto enquanto está aberta (também na barra de tarefas). Volta mais tarde.");
                return;
            }
            AnalyticsSummary.Text = Loc.T($"{sum.Samples} medições · de {sum.From:dd/MM HH:mm} a {sum.To:dd/MM HH:mm}");
            var temp = sum.GpuTemp.Max is double t ? $"{t:N0} °C" : "—";
            var drive = sum.DriveFreeGb is double f ? $"{f:N1} GB" : "—";
            var change = sum.DriveFreeChangeGb is double d ? Loc.T($" ({d:+0.0;-0.0} GB no período)") : "";
            AnalyticsStats.Text = string.Join("\n", new[]
            {
                Loc.T($"CPU: média {Pct(sum.Cpu.Avg)} · pico {Pct(sum.Cpu.Max)}"),
                Loc.T($"RAM: média {Pct(sum.Ram.Avg)} · pico {Pct(sum.Ram.Max)}"),
                Loc.T($"GPU: média {Pct(sum.Gpu.Avg)} · pico {Pct(sum.Gpu.Max)}"),
                Loc.T($"Temperatura máxima da GPU: {temp}"),
                Loc.T($"Espaço livre no disco do Windows: {drive}{change}"),
            });
        }
        catch (OperationCanceledException) { AnalyticsSummary.Text = Loc.T("Cancelado."); }
        catch (Exception ex)
        {
            App.Log(ex);
            AnalyticsSummary.Text = Ui.Error(ex, Loc.T("Não deu para ler os dados: "));
        }
        finally { _analyticsBusy = false; }
    }

    static string Pct(double? v) => v is double x ? $"{x:N0}%" : "—";

    async void AnalyticsRange_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string t } || AnalyticsSummary is null) return;
        _analyticsRange = Enum.Parse<MetricRange>(t);
        _analyticsCts?.Cancel();
        while (_analyticsBusy) await Task.Delay(50);
        await LoadAnalyticsAsync();
    }

    async void AnalyticsExport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = Loc.T("Exportar desempenho"),
            Filter = "CSV|*.csv",
            FileName = $"rigwise-desempenho-{DateTime.Now:yyyyMMdd}.csv",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var range = _analyticsRange;
            var csv = await Task.Run(() => MetricsLog.ToCsv(MetricsLog.Load(range, DateTime.Now)));
            await File.WriteAllTextAsync(dlg.FileName, csv);
            AnalyticsSummary.Text = Loc.T($"Exportado para {dlg.FileName}");
        }
        catch (Exception ex) { MessageBox.Show(this, Ui.Error(ex, Loc.T("Não deu para exportar: ")), "Rigwise", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
