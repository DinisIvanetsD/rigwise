using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Rigwise.Core;
using Rigwise.Core.Hardware;
using Rigwise.Core.History;
using Rigwise.Core.Monitoring;
using Rigwise.Core.Util;

namespace Rigwise.App;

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

    // O mostrador meia-lua do Início (TickGauge): a fração acesa, o número grande, a unidade e o rótulo.
    // Para CPU/GPU é a temperatura; para RAM/disco é a utilização. Independente de Percent (que guarda a carga).
    double _gaugeValue;
    string _gaugeText = "—", _gaugeUnit = "", _gaugeLabel = "";
    public double GaugeValue { get => _gaugeValue; private set => Set(ref _gaugeValue, value); }
    public string GaugeText { get => _gaugeText; private set => Set(ref _gaugeText, value); }
    public string GaugeUnit { get => _gaugeUnit; private set => Set(ref _gaugeUnit, value); }
    public string GaugeLabel { get => _gaugeLabel; private set => Set(ref _gaugeLabel, value); }

    /// <summary>Define o mostrador: fração acesa (0–100), número, unidade e rótulo.</summary>
    public void SetGauge(double fill, string text, string unit, string label)
    {
        GaugeValue = Math.Clamp(fill, 0, 100);
        GaugeText = text;
        GaugeUnit = unit;
        GaugeLabel = label;
    }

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

    /// <summary>As últimas leituras reais (no máximo 24, uma por atualização), para o mini-gráfico. Sem leitura não entra nada.</summary>
    readonly Queue<double> _history = new();
    public PointCollection Spark { get; private set; } = new();

    /// <summary>Quando houve a última leitura boa (para saber se o valor mostrado já é antigo).</summary>
    public DateTime? LastOk { get; private set; }

    /// <summary>Uma leitura boa: valor, barra e mini-gráfico.</summary>
    public void Reading(double percent, string value)
    {
        Value = value;
        Percent = percent;
        LastOk = DateTime.Now;
        _history.Enqueue(Math.Clamp(percent, 0, 100));
        while (_history.Count > 24) _history.Dequeue();
        // em píxeis do Polyline do cartão (84 × 30), escala fixa 0–100%; as leituras novas entram pela direita
        var pts = new PointCollection();
        var i = 24 - _history.Count;
        foreach (var v in _history) pts.Add(new(i++ * 84 / 23.0, 30 - v * 30 / 100));
        Spark = _history.Count >= 3 ? pts : new(); // com 1–2 pontos não é um gráfico
        Raise(nameof(Spark));
    }

    /// <summary>A leitura falhou agora: até 30 s mostra o último valor com a idade; depois disso, "—".</summary>
    public void Missed(string why)
    {
        var age = Dashboard.Age(LastOk, DateTime.Now);
        if (age == Dashboard.Freshness.Expired)
        {
            Value = "—";
            Percent = 0;
            Detail = why;
            Level = Severity.Info;
        }
        else if (age == Dashboard.Freshness.Stale)
            Detail = Loc.T($"{why} · última leitura há {(DateTime.Now - LastOk!.Value).TotalSeconds:N0} s");
    }
}

/// <summary>Uma linha da "Atividade recente".</summary>
/// <param name="Tab">a aba que abre ao clicar (onde se vê mais sobre o evento)</param>
public sealed record ActivityVm(string Glyph, string Title, string Detail, string When, SolidColorBrush Brush, string Tab);

public partial class MainWindow
{
    readonly HwCardVm _cpuCard = new("\uE950", "CPU", "ComponentsTab");
    readonly HwCardVm _gpuCard = new("\uE7F4", "GPU", "ComponentsTab");
    readonly HwCardVm _ramCard = new("\uE964", "RAM", "MonitorTab");
    readonly HwCardVm _diskCard = new("\uEDA2", Loc.T("DISCO"), "StorageTab");

    HardwareNames? _hw;
    readonly CpuSampler _dashCpu = new();
    bool _sensorsBusy, _activityBusy, _activityDirty = true;
    readonly DispatcherTimer _sensorTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    CancellationTokenSource? _sensorCts;

    async void StartDashboard()
    {
        // o nome da conta do Windows muitas vezes não é o nome da pessoa (ex.: "joao_ab12"): não se usa
        WelcomeText.Text = Loc.T("Bem-vindo de volta");
        CpuCard.Content = _cpuCard;
        GpuCard.Content = _gpuCard;
        RamCard.Content = _ramCard;
        DiskCard.Content = _diskCard;
        // o TabItem é só o cabeçalho (escondido): a largura da página é a do TabControl
        HwGrid.Columns = 2; // 2×2 de mostradores grandes (estilo IQON), em vez de 4 estreitos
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
        // sair do Início ou minimizar cancela a leitura em curso (o nvidia-smi é terminado se mais ninguém a quiser)
        Tabs.SelectionChanged += (_, e) => { if (e.OriginalSource == Tabs && Tabs.SelectedItem != HomeTab) _sensorCts?.Cancel(); };
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) _sensorCts?.Cancel(); };
        _sensorTimer.Start();
        await RefreshSensorsAsync();
    }

    /// <summary>
    /// Lê tudo o que os cartões mostram, de 5 em 5 s, só com o Início à vista. Cada cartão é independente: se um
    /// sensor falha, esse cartão diz porquê (e o valor antigo envelhece até desaparecer) e os outros continuam.
    /// </summary>
    async Task RefreshSensorsAsync()
    {
        if (_sensorsBusy || _hw is null) return;
        _sensorsBusy = true;
        try
        {
            var hw = _hw;
            var ct = (_sensorCts = new CancellationTokenSource()).Token;
            // o CPU lê-se dentro da app (contadores do Windows com tempo limite de 3 s e LibreHardwareMonitor): não se
            // interrompe a meio, mas se o Início for fechado entretanto o resultado não se mostra
            var cpuTask = Task.Run(() => CpuThermal.Read(hw.CpuBaseGHz));
            var gpuTask = GpuMonitor.Shared.GetAsync(null, ct);
            var cpuLoad = _dashCpu.Sample();
            var mem = SystemInfo.GetMemory();

            _cpuCard.Reading(cpuLoad, $"{cpuLoad:N0}%");
            _ramCard.Reading(mem.LoadPercent, $"{mem.LoadPercent}%");
            _ramCard.Detail = Loc.T($"{mem.UsedGb:N1} de {mem.TotalGb:N1} GB em uso");
            _ramCard.Level = Dashboard.RamLoad(mem.LoadPercent);
            _ramCard.SetGauge(mem.LoadPercent, $"{mem.LoadPercent}", "%", Loc.T("Utilização"));
            RefreshDisk();

            try
            {
                var cpu = await cpuTask;
                if (!ct.IsCancellationRequested) ShowCpu(cpu);
            }
            catch (Exception ex) { App.Log(ex); _cpuCard.Detail = Loc.T("Temperatura: a leitura falhou"); _cpuCard.Level = Severity.Info; }

            // cancelar (saiu-se do Início ou minimizou-se) não é uma falha do sensor: não se mostra nada nem se regista
            try { ShowGpu(await gpuTask); }
            catch (OperationCanceledException) { }
        }
        catch (Exception ex) { App.Log(ex); }
        finally
        {
            _sensorCts?.Dispose();
            _sensorCts = null;
            _sensorsBusy = false;
        }
    }

    void ShowCpu(CpuState cpu)
    {
        var parts = new List<string>();
        if (cpu.TempC is int t) parts.Add($"{t} °C");
        if (cpu.SpeedGHz is double ghz) parts.Add($"{ghz:0.0#} GHz");
        // sem temperatura diz-se porquê: num Ryzen ou Core de secretária o Windows só a dá com o PawnIO e administrador
        if (cpu.TempC is null)
            parts.Add(!Admin.IsElevated ? Loc.T("temp.: falta administrador")
                : !CpuThermal.PawnIoInstalled ? Loc.T("temp.: falta o PawnIO")
                : Loc.T("temp.: indisponível"));
        _cpuCard.Detail = string.Join(" · ", parts);
        _cpuCard.Level = cpu.ThermalThrottling ? Severity.Critical : Dashboard.CpuTemp(cpu.TempC);
        // o mostrador mostra a temperatura; a meia-lua enche-se com os °C (0–100). Sem sensor fica "—".
        if (cpu.TempC is int ct) _cpuCard.SetGauge(ct, $"{ct}", "°C", Loc.T("Temperatura"));
        else _cpuCard.SetGauge(0, "—", "°C", Loc.T("Temperatura"));
    }

    /// <summary>
    /// A placa vem do GpuMonitor (a mesma leitura do Centro de saúde e de O meu PC): NVIDIA pelo nvidia-smi, AMD e
    /// Intel pelo LibreHardwareMonitor; o uso, se a placa não o der, pelos contadores do Windows.
    /// </summary>
    void ShowGpu(GpuSnapshot s)
    {
        var g = s.Primary;
        if (s.Load is double l) _gpuCard.Reading(l, $"{l:N0}%");

        if (g is not null)
        {
            _gpuCard.Model = g.Name;
            var gp = new List<string>();
            if (g.TempC is int gt) gp.Add($"{gt} °C");
            else gp.Add(Loc.T("temperatura: o driver não a dá"));
            if (g.PowerW is double w) gp.Add($"{w:0} W");
            if (g.FanPercent is int f) gp.Add(Loc.T($"ventoinha {f}%"));
            _gpuCard.Detail = string.Join(" · ", gp);
            _gpuCard.Level = Dashboard.GpuTemp(g.TempC);
            if (g.TempC is int gtg) _gpuCard.SetGauge(gtg, $"{gtg}", "°C", Loc.T("Temperatura"));
            else _gpuCard.SetGauge(0, "—", "°C", Loc.T("Temperatura"));
        }
        else if (s.AnyFailed)
        {
            // uma fonte que respondia deixou de responder: não se confunde com "esta placa não dá"
            if (s.Load is null) _gpuCard.Missed(Loc.T("A leitura da placa falhou"));
            else { _gpuCard.Detail = Loc.T("Temperatura: a leitura falhou agora"); _gpuCard.Level = Severity.Info; }
        }
        else if (s.Load is null) _gpuCard.Missed(Loc.T("O Windows não dá o uso desta placa"));
        else
        {
            _gpuCard.Detail = Loc.T("Temperatura: o driver desta placa não a dá");
            _gpuCard.Level = Severity.Info;
        }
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
            _diskCard.SetGauge(100 - freePct, $"{100 - freePct:N0}", "%", Loc.T("Utilização"));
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
            _ when _scanning => Loc.T("A analisar o PC…"),
            null when _scanError is not null => Loc.T("A análise falhou: tenta outra vez"),
            null => Loc.T("Ainda sem diagnóstico"),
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
                TimelineKind.Crash => new ActivityVm("\uE7BA", e.Title, e.Source, WhenText(e.When), Palette.Critical, "DiagTab"),
                TimelineKind.AppCrash => new ActivityVm("\uE7BA", e.Title, e.Source, WhenText(e.When), Palette.Warning, "HistoryTab"),
                TimelineKind.Driver => new ActivityVm("\uE90F", e.Title, e.Source, WhenText(e.When), Palette.Info, "DriversTab"),
                TimelineKind.Update or TimelineKind.StoreApp => new ActivityVm("\uE895", e.Title, e.Source, WhenText(e.When), Palette.Info, "HistoryTab"),
                TimelineKind.Program => new ActivityVm("\uE7B8", e.Title, e.Source, WhenText(e.When), Palette.Muted, "AppsTab"),
                _ => new ActivityVm("\uE945", e.Title, e.Detail.Length > 0 ? e.Detail : "Rigwise", WhenText(e.When), Palette.Ok, "HistoryTab"),
            })).ToList();

            if (_lastScan is DateTime scan)
            {
                var n = _findings.Count(f => f.Severity is Severity.Critical or Severity.Warning);
                items.Add((scan, new ActivityVm("\uE9D9",
                    n == 0 ? Loc.T("Diagnóstico: nada de urgente") : Loc.T($"Diagnóstico: {n} problema(s)"),
                    Loc.T("Análise do PC"), WhenText(scan), n == 0 ? Palette.Ok : Palette.Warning, "DiagTab")));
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
