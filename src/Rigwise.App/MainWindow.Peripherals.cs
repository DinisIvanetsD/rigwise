using System.Windows;
using System.Windows.Media;
using Rigwise.Core;
using Rigwise.Core.Hardware;
using Rigwise.Core.Util;

namespace Rigwise.App;

public sealed record PeripheralVm(Peripheral P)
{
    public string Icon => P.Kind switch
    {
        PeripheralKind.Keyboard => "⌨", PeripheralKind.Mouse => "🖱", PeripheralKind.Controller => "🎮", PeripheralKind.Audio => "🎧",
        PeripheralKind.Camera => "📷", PeripheralKind.Monitor => "🖥", PeripheralKind.Printer => "🖨", PeripheralKind.Bluetooth => "ᛒ",
        _ => "💾",
    };
    public string KindText => P.Kind switch
    {
        PeripheralKind.Keyboard => Loc.T("Teclado"), PeripheralKind.Mouse => Loc.T("Rato"), PeripheralKind.Controller => Loc.T("Comando"),
        PeripheralKind.Audio => Loc.T("Áudio"), PeripheralKind.Camera => Loc.T("Câmara"), PeripheralKind.Monitor => Loc.T("Monitor"),
        PeripheralKind.Printer => Loc.T("Impressora"), PeripheralKind.Bluetooth => "Bluetooth", _ => Loc.T("Disco USB"),
    };
    public string Name => P.Count > 1 ? $"{P.Name} (×{P.Count})" : P.Name;
    public string Detail => string.Join(" · ", new[]
    {
        KindText, P.Usb ? "USB" : null, P.Manufacturer,
        P.DriverVersion is { } v ? Loc.T($"driver {v}") : null,
        P.DriverDate is DateTime d ? d.ToString("dd/MM/yyyy") : null,
    }.Where(x => !string.IsNullOrEmpty(x)));
    public string Status => P.Problem is null ? Loc.T("A funcionar") : Loc.T("Com erro");
    public string? Problem => P.Problem;
    public Visibility ProblemVisibility => P.Problem is null ? Visibility.Collapsed : Visibility.Visible;
    Severity Sev => P.Problem is null ? Severity.Ok : Severity.Warning;
    public SolidColorBrush Brush => Palette.For(Sev);
    public SolidColorBrush Soft => Palette.Soft(Sev);
}

/// <summary>Periféricos ligados e o estado do driver (só lê; reparar faz-se na aba Drivers).</summary>
public partial class MainWindow
{
    bool _periphBusy, _periphLoaded;

    async Task LoadPeripheralsAsync()
    {
        if (_periphBusy) return;
        _periphBusy = _periphLoaded = true;
        PeriphRefreshButton.IsEnabled = false;
        PeriphSummary.Text = Loc.T("A procurar periféricos…");
        try
        {
            var list = await Peripherals.ListAsync();
            PeriphList.ItemsSource = list.Select(p => new PeripheralVm(p)).ToList();
            var bad = list.Count(p => p.Problem != null);
            PeriphSummary.Text = list.Count == 0 ? Loc.T("Não foram encontrados periféricos.")
                : bad == 0 ? Loc.T($"{list.Count} periféricos · todos a funcionar")
                : Loc.T($"{list.Count} periféricos · {bad} com erro");
        }
        catch (Exception ex)
        {
            App.Log(ex);
            PeriphSummary.Text = Ui.Error(ex, Loc.T("Não deu para ler os periféricos: "));
        }
        finally
        {
            _periphBusy = false;
            PeriphRefreshButton.IsEnabled = true;
        }
    }

    async void PeriphRefresh_Click(object sender, RoutedEventArgs e) => await LoadPeripheralsAsync();
    void PeriphDevMgr_Click(object sender, RoutedEventArgs e) => Peripherals.OpenDeviceManager();
    void PeriphBluetooth_Click(object sender, RoutedEventArgs e) => Peripherals.OpenBluetoothSettings();
    void PeriphPrinters_Click(object sender, RoutedEventArgs e) => Peripherals.OpenPrinterSettings();
    void PeriphFix_Click(object sender, RoutedEventArgs e) => Tabs.SelectedItem = DriversTab;
}
