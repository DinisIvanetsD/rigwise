using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCOptimizer.Core;
using PCOptimizer.Core.Diagnostics;
using PCOptimizer.Core.Hardware;
using PCOptimizer.Core.History;
using PCOptimizer.Core.Storage;
using PCOptimizer.Core.Util;

namespace PCOptimizer.App;

/// <summary>Uma verificação do Centro de saúde. Tudo vem de leituras do Windows; sem leitura, o estado é "Sem sensor".</summary>
public sealed record HealthCheckVm(string Glyph, string Title, string Detail, Severity Level, string ActionLabel, string Tab, string? StatusOverride = null)
{
    public string Status => StatusOverride ?? HwCardVm.LevelText(Level);
    public SolidColorBrush StatusBrush => Palette.For(Level);
    public SolidColorBrush StatusSoft => Palette.Soft(Level);
}

/// <summary>Centro de saúde: discos (SMART), temperaturas, estabilidade do Windows, bateria e o teste de RAM, num só sítio. Só lê.</summary>
public partial class MainWindow
{
    bool _healthBusy, _healthLoaded;

    async Task LoadHealthCenterAsync()
    {
        if (_healthBusy) return;
        _healthBusy = true;
        _healthLoaded = true;
        HealthRefreshButton.IsEnabled = false;
        HealthSummary.Text = Loc.T("A verificar…");
        try
        {
            // tudo em paralelo; cada leitura que falhe só esconde a sua parte
            var disksTask = Safe(DiskHealth.ReadAsync());
            var stabilityTask = Safe(Task.Run(() =>
            {
                var since = EventLogCheck.Since;
                var ev = Timeline.Build(30).Where(e => e.When >= since).ToList();
                // anulável: se a leitura falhar fica null, e não "0 crashes" (que seria inventar que está tudo bem)
                var blue = ev.Count(e => e.Kind == TimelineKind.Crash && e.Title == Timeline.BlueScreenTitle);
                return ((int Blue, int Shutdowns, int Apps)?)(blue, ev.Count(e => e.Kind == TimelineKind.Crash) - blue, ev.Count(e => e.Kind == TimelineKind.AppCrash));
            }));
            var batteryTask = Safe(Task.Run(Battery.List));
            var cpuTask = _hw is null ? Task.FromResult<CpuState?>(null) : Safe(Task.Run(() => (CpuState?)CpuThermal.Read(_hw.CpuBaseGHz)));
            var gpuTask = Safe(GpuMonitor.Shared.GetAsync());
            await Task.WhenAll(disksTask, stabilityTask, batteryTask, cpuTask, gpuTask);

            var checks = new List<HealthCheckVm>();

            if (disksTask.Result is { Count: > 0 } disks)
                checks.AddRange(disks.Select(d => new HealthCheckVm("", d.Name, DiskDetail(d), Dashboard.Disk(d.Level), Loc.T("Ver discos"), "StorageTab")));
            else
                checks.Add(new("", Loc.T("Discos"), Loc.T("O Windows não devolveu o estado dos discos."), Severity.Info, Loc.T("Ver discos"), "StorageTab"));

            if (stabilityTask.Result is { } st)
                checks.Add(new("", Loc.T("Estabilidade do Windows"),
                    Loc.T($"{st.Blue} ecrã(s) azul(is) · {st.Shutdowns} desligar(es) de repente (pode ser falta de luz) · {st.Apps} programa(s) fecharam com erro · {EventLogCheck.PeriodText}"),
                    Dashboard.Stability(st.Blue, st.Shutdowns), Loc.T("Ver no Diagnóstico"), "DiagTab"));

            var cpu = cpuTask.Result;
            checks.Add(cpu?.TempC is int ct
                ? new("", Loc.T("Temperatura do processador"),
                    $"{ct} °C" + (cpu.ThermalThrottling ? Loc.T(" · a abrandar por calor") : ""),
                    cpu.ThermalThrottling ? Severity.Critical : Dashboard.CpuTemp(ct), Loc.T("Ver componentes"), "ComponentsTab")
                : new("", Loc.T("Temperatura do processador"),
                    Loc.T("Sem leitura: precisa do driver PawnIO (pawnio.eu) e da app como administrador."),
                    cpu?.ThermalThrottling == true ? Severity.Critical : Severity.Info, Loc.T("Ver componentes"), "ComponentsTab"));

            // a mesma leitura do Início (GpuMonitor): NVIDIA pelo nvidia-smi, AMD e Intel pelo LibreHardwareMonitor
            var gpu = gpuTask.Result;
            checks.Add(gpu?.Primary is { } g
                ? new("", Loc.T("Temperatura da placa gráfica"),
                    g.Name + (g.TempC is int gt ? $" · {gt} °C" : Loc.T(" · esta placa não dá a temperatura ao Windows")) + (Sensors.GpuWarning(g) is { } w ? " · " + w : ""),
                    Dashboard.GpuTemp(g.TempC), Loc.T("Ver componentes"), "ComponentsTab")
                : new("", Loc.T("Temperatura da placa gráfica"),
                    gpu is null || gpu.AnyFailed ? Loc.T("Sem leitura: a leitura da placa falhou agora.") : Loc.T("Sem leitura: o driver desta placa não dá a temperatura."),
                    Severity.Info, Loc.T("Ver componentes"), "ComponentsTab"));

            foreach (var b in batteryTask.Result ?? new())
            {
                var h = Battery.HealthPercent(b.DesignedMWh, b.FullMWh);
                checks.Add(new("", Loc.T("Bateria"),
                    (h is int hp ? Battery.HealthText(hp) : Loc.T("Capacidade desconhecida")) + (b.Cycles > 0 ? Loc.T($" · {b.Cycles} ciclos") : ""),
                    Dashboard.BatteryHealth(h), Loc.T("Ver componentes"), "ComponentsTab"));
            }

            checks.Add(new("", Loc.T("Memória RAM"), Loc.T("Procura erros na RAM sem reiniciar o PC. Demora alguns minutos."),
                Severity.Info, Loc.T("Testar a RAM"), "RamTab", Loc.T("Teste manual")));

            HealthChecks.ItemsSource = checks;
            var bad = checks.Count(c => c.Level is Severity.Warning or Severity.Critical);
            HealthSummary.Text = bad == 0
                ? Loc.T($"Tudo em ordem · {checks.Count} verificações")
                : Loc.T($"{bad} de {checks.Count} verificações precisam de atenção");
        }
        catch (Exception ex)
        {
            App.Log(ex);
            HealthSummary.Text = Ui.Error(ex, Loc.T("A verificação falhou: "));
        }
        finally
        {
            HealthRefreshButton.IsEnabled = true;
            _healthBusy = false;
        }
    }

    static async Task<T?> Safe<T>(Task<T> task)
    {
        try { return await task; }
        catch (Exception ex) { App.Log(ex); return default; }
    }

    static string DiskDetail(DiskHealthInfo d)
    {
        var parts = new List<string>();
        if (d.Letters.Length > 0) parts.Add(string.Join(", ", d.Letters.Select(l => l + ":")));
        if (d.TempC is int t) parts.Add($"{t} °C");
        if (d.WearPercent is int w) parts.Add(Loc.T($"desgaste {w}%"));
        if (d.PowerOnHours is long h) parts.Add(Loc.T($"{h:N0} h ligado"));
        if (d.Errors is long e) parts.Add(Loc.T($"{e:N0} erros"));
        return parts.Count > 0 ? string.Join(" · ", parts) : Loc.T("O Windows não dá mais detalhes deste disco.");
    }

    async void HealthRefresh_Click(object sender, RoutedEventArgs e) => await LoadHealthCenterAsync();

    void HealthGo_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is string tab && FindName(tab) is TabItem t) Tabs.SelectedItem = t;
    }
}
