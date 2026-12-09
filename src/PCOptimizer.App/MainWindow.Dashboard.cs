using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PCOptimizer.Core;
using PCOptimizer.Core.Hardware;
using PCOptimizer.Core.History;
using PCOptimizer.Core.Monitoring;
using PCOptimizer.Core.Util;

namespace PCOptimizer.App;

/// <summary>Um cartão de hardware do Início (CPU, GPU, RAM, disco). Só mostra o que foi medido: sem leitura fica "—".</summary>
public sealed class HwCardVm : Observable
{
    public HwCardVm(string glyph, string title, string tab) => (Glyph, Title, Tab) = (glyph, title, tab);

    public string Glyph { get; }
    public string Title { get; }
    /// <summary>A aba que o "Ver detalhes" abre.</summary>
    public string Tab { get; }

    string _model = "…", _value = "—", _detail = "", _status = "";
    double _percent;
    Severity _level = Severity.Info;

    public string Model { get => _model; set => Set(ref _model, value); }
    public string Value { get => _value; set => Set(ref _value, value); }
    public string Detail { get => _detail; set => Set(ref _detail, value); }
    public double Percent { get => _percent; set => Set(ref _percent, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }

    public Severity Level
    {
        get => _level;
        set
        {
            Set(ref _level, value);
            Status = LevelText(value);
            Raise(nameof(StatusBrush));
            Raise(nameof(StatusSoft));
        }
    }

    public static string LevelText(Severity level) => level switch
    {
        Severity.Ok => Loc.T("Bom"),
        Severity.Warning => Loc.T("Atenção"),
        Severity.Critical => Loc.T("Crítico"),
        _ => Loc.T("Sem sensor"),
    };

    public SolidColorBrush StatusBrush => Palette.For(_level);
    public SolidColorBrush StatusSoft => Palette.Soft(_level);
}

/// <summary>Uma linha da "Atividade recente".</summary>
public sealed record ActivityVm(string Glyph, string Title, string Detail, string When, SolidColorBrush Brush);

public partial class MainWindow
{
    readonly HwCardVm _cpuCard = new("\uE950", "CPU", "ComponentsTab");
    readonly HwCardVm _gpuCard = new("\uE7F4", "GPU", "ComponentsTab");
    readonly HwCardVm _ramCard = new("\uE964", "RAM", "MonitorTab");
    readonly HwCardVm _diskCard = new("\uEDA2", Loc.T("DISCO"), "StorageTab");

    HardwareNames? _hw;
    bool _sensorsBusy, _activityBusy, _activityDirty = true;
    readonly DispatcherTimer _sensorTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    async void StartDashboard()
    {
        // o nome da conta do Windows muitas vezes não é o nome da pessoa (ex.: "joao_ab12"): não se usa
        WelcomeText.Text = Loc.T("Bem-vindo de volta");
        CpuCard.Content = _cpuCard;
        GpuCard.Content = _gpuCard;
        RamCard.Content = _ramCard;
        DiskCard.Content = _diskCard;
        // o TabItem é só o cabeçalho (escondido): a largura da página é a do TabControl
        Tabs.SizeChanged += (_, _) => HwGrid.Columns = Tabs.ActualWidth < 1000 ? 2 : 4;
        ChangeLog.Changed += () => Dispatcher.BeginInvoke(() =>
        {
            _activityDirty = true;
            if (Tabs.SelectedItem == HomeTab) _ = LoadActivityAsync();
        });

        try { _hw = await Task.Run(Dashboard.ReadNames); }
        catch (Exception ex) { App.Log(ex); }
        _cpuCard.Model = _hw?.CpuName ?? "CPU";
        _ramCard.Model = _hw?.RamSummary ?? Loc.T("Memória");
        _gpuCard.Model = _hw?.GpuNames.FirstOrDefault() ?? Loc.T("Nenhuma placa gráfica encontrada");
        RefreshDisk();

        // os sensores só se leem com o Início à vista (o nvidia-smi e o WMI custam alguma coisa)
        _sensorTimer.Tick += async (_, _) =>
        {
            if (Tabs.SelectedItem == HomeTab && IsVisible && WindowState != WindowState.Minimized) await RefreshSensorsAsync();
        };
        _sensorTimer.Start();
        await RefreshSensorsAsync();
    }

    /// <summary>CPU e RAM ao vivo, a partir do mesmo monitor que alimenta a aba Monitor (a cada poucos segundos).</summary>
    void UpdateDashboardLive(MonitorSnapshot s)
    {
        _cpuCard.Value = $"{s.CpuPercent:N0}%";
        _cpuCard.Percent = s.CpuPercent;
        _ramCard.Value = $"{s.Memory.LoadPercent}%";
        _ramCard.Percent = s.Memory.LoadPercent;
        _ramCard.Detail = Loc.T($"{s.Memory.UsedGb:N1} de {s.Memory.TotalGb:N1} GB em uso");
        _ramCard.Level = Dashboard.RamLoad(s.Memory.LoadPercent);
    }

    async Task RefreshSensorsAsync()
    {
        if (_sensorsBusy || _hw is null) return;
        _sensorsBusy = true;
        try
        {
            var cpuTask = Task.Run(() => CpuThermal.Read(_hw.CpuBaseGHz));
            var gpus = await Sensors.NvidiaAsync();
            var cpu = await cpuTask;

            var parts = new List<string>();
            if (cpu.TempC is int t) parts.Add($"{t} °C");
            if (cpu.SpeedGHz is double ghz) parts.Add($"{ghz:0.0#} GHz");
            _cpuCard.Detail = parts.Count > 0 ? string.Join(" · ", parts) : Loc.T("Temperatura: sem leitura");
            _cpuCard.Level = cpu.ThermalThrottling ? Severity.Critical : Dashboard.CpuTemp(cpu.TempC);

            // o nvidia-smi só existe com placas NVIDIA; nas outras não há leitura (e não se inventa uma)
            if (gpus.FirstOrDefault() is { } g)
            {
                _gpuCard.Model = g.Name;
                _gpuCard.Value = g.LoadPercent is int load ? $"{load}%" : "—";
                _gpuCard.Percent = g.LoadPercent ?? 0;
                var gp = new List<string>();
                if (g.TempC is int gt) gp.Add($"{gt} °C");
                if (g.PowerW is double w) gp.Add($"{w:0} W");
                if (g.FanPercent is int f) gp.Add(Loc.T($"ventoinha {f}%"));
                _gpuCard.Detail = gp.Count > 0 ? string.Join(" · ", gp) : Loc.T("Temperatura: sem leitura");
                _gpuCard.Level = Dashboard.GpuTemp(g.TempC);
            }
            else
            {
                _gpuCard.Detail = Loc.T("Uso e temperatura: só em placas NVIDIA");
                _gpuCard.Level = Severity.Info;
            }
            RefreshDisk();
        }
        catch (Exception ex) { App.Log(ex); }
        finally { _sensorsBusy = false; }
    }

    void RefreshDisk()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var d = new DriveInfo(root);
            if (!d.IsReady || d.TotalSize <= 0) return;
            var free = d.AvailableFreeSpace;
            var freePct = 100.0 * free / d.TotalSize;
            _diskCard.Model = $"{root.TrimEnd('\\')}  ·  " + (_hw?.SystemDiskName ?? Loc.T("Disco do sistema"));
            _diskCard.Value = $"{100 - freePct:N0}%";
            _diskCard.Percent = 100 - freePct;
            _diskCard.Detail = Loc.T($"{SystemInfo.FormatBytes(free)} livres de {SystemInfo.FormatBytes(d.TotalSize)}");
            _diskCard.Level = Dashboard.SystemDiskFree(freePct, free / 1073741824.0);
        }
        catch (Exception ex) { App.Log(ex); }
    }

    /// <summary>O estado no cabeçalho e o número de avisos (os problemas do último diagnóstico). Chamado pelo RefreshHome.</summary>
    void RefreshHeader(int problems)
    {
        var brush = _healthScore is not int s ? Palette.Muted : s >= 80 ? Palette.Ok : s >= 50 ? Palette.Warning : Palette.Critical;
        StatusDot.Fill = brush;
        StatusText.Text = _healthScore switch
        {
            null => Loc.T("A analisar o PC…"),
            >= 80 => Loc.T("O PC está em boa forma"),
            >= 50 => Loc.T("O PC precisa de atenção"),
            _ => Loc.T("O PC tem problemas sérios"),
        };
        NotifyCount.Text = problems > 9 ? "9+" : problems.ToString();
        NotifyBadge.Visibility = problems > 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeProblemsText.Text = _lastScan is null ? "—" : problems.ToString();
        HomeLastScanText.Text = _lastScan is DateTime t ? WhenText(t) : "—";

        if (_activityDirty || _activityFor != _lastScan) _ = LoadActivityAsync();
    }

    DateTime? _activityFor;

    /// <summary>Atividade recente: o último diagnóstico, as mudanças da Rigwise e o que o Windows registou (crashes, drivers, atualizações).</summary>
    async Task LoadActivityAsync()
    {
        if (_activityBusy) return;
        _activityBusy = true;
        _activityDirty = false;
        _activityFor = _lastScan;
        try
        {
            var events = await Task.Run(() => Timeline.Build(14));
            var items = events.OrderByDescending(e => e.When).Take(7).Select(e => (e.When, Vm: e.Kind switch
            {
                TimelineKind.Crash or TimelineKind.AppCrash => new ActivityVm("\uE7BA", e.Title, e.Source, WhenText(e.When), Palette.Critical),
                TimelineKind.Driver => new ActivityVm("\uE90F", e.Title, e.Source, WhenText(e.When), Palette.Info),
                TimelineKind.Update or TimelineKind.StoreApp => new ActivityVm("\uE895", e.Title, e.Source, WhenText(e.When), Palette.Info),
                TimelineKind.Program => new ActivityVm("\uE7B8", e.Title, e.Source, WhenText(e.When), Palette.Muted),
                _ => new ActivityVm("\uE945", e.Title, e.Detail.Length > 0 ? e.Detail : "Rigwise", WhenText(e.When), Palette.Ok),
            })).ToList();

            if (_lastScan is DateTime scan)
            {
                var n = _findings.Count(f => f.Severity is Severity.Critical or Severity.Warning);
                items.Add((scan, new ActivityVm("\uE9D9",
                    n == 0 ? Loc.T("Diagnóstico: nada de urgente") : Loc.T($"Diagnóstico: {n} problema(s)"),
                    Loc.T("Análise do PC"), WhenText(scan), n == 0 ? Palette.Ok : Palette.Warning)));
            }

            var list = items.OrderByDescending(i => i.When).Take(7).Select(i => i.Vm).ToList();
            ActivityList.ItemsSource = list;
            ActivityEmpty.Text = Loc.T("Nada nos últimos 14 dias.");
            ActivityEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            ActivityEmpty.Text = Ui.Error(ex, Loc.T("Não foi possível ler a atividade: "));
            ActivityEmpty.Visibility = Visibility.Visible;
        }
        finally { _activityBusy = false; }
    }

    static string WhenText(DateTime t) =>
        t.Date == DateTime.Today ? Loc.T($"hoje, {t:HH:mm}")
        : t.Date == DateTime.Today.AddDays(-1) ? Loc.T($"ontem, {t:HH:mm}")
        : $"{t:dd/MM HH:mm}";

    void HwDetails_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is string tab && FindName(tab) is TabItem t) Tabs.SelectedItem = t;
    }

    void Notify_Click(object sender, RoutedEventArgs e) => Tabs.SelectedItem = DiagTab;
}
