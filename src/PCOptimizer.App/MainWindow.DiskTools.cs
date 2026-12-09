using System.IO;
using System.Windows;
using PCOptimizer.Core.Storage;
using PCOptimizer.Core.Util;

namespace PCOptimizer.App;

/// <summary>Saúde e velocidade dos discos, nos cartões dos discos do espaço em disco.</summary>
public partial class MainWindow
{
    /// <summary>Lê o estado de saúde em segundo plano e escreve-o em cada cartão (o cartão aparece logo, sem esperar).</summary>
    async Task LoadHealthAsync(List<DriveVm> vms)
    {
        var health = await DiskHealth.ReadAsync();
        foreach (var vm in vms)
        {
            var letter = vm.Drive.Letter.TrimEnd(':');
            if (health.FirstOrDefault(h => h.Letters.Contains(letter, StringComparer.OrdinalIgnoreCase)) is not { } h) continue;
            vm.HealthText = h.Summary;
            vm.HealthTip = h.Tooltip;
            vm.HealthBrush = h.Level switch { HealthLevel.Bad => Palette.Critical, HealthLevel.Warning => Palette.Warning, HealthLevel.Good => Palette.Ok, _ => Palette.Muted };
        }
    }

    async void DriveSpeed_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DriveVm vm }) return;
        var system = string.Equals(vm.Drive.Letter, Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        var folder = system ? Path.GetTempPath() : Path.Combine(vm.Drive.Root, ".rigwise-speedtest");
        vm.Busy = true;
        vm.Message = Loc.T("A medir a velocidade… (escreve e lê 256 MB)");
        try { vm.Message = (await DiskSpeed.RunAsync(folder)).Text; }
        catch (Exception ex) { vm.Message = Ui.Error(ex, ""); }
        finally { vm.Busy = false; }
    }
}
