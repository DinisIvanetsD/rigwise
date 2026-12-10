using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rigwise.Core;
using Rigwise.Core.Services;
using Rigwise.Core.Util;

namespace Rigwise.App;

public sealed record ServiceVm(ServiceInfo S)
{
    public string Title => S.DisplayName;
    public string Detail => $"{S.Name} · " + (S.Running ? Loc.T("a correr") : Loc.T("parado")) + " · " + Loc.T($"arranque {ServiceManager.ModeText(S.StartMode)}");
    public string Description => S.Description ?? "";
    public string ToggleText => S.Running ? Loc.T("Parar") : Loc.T("Iniciar");
    public bool CanToggle => S.Running ? S.CanStop : S.StartMode != ServiceStartMode.Disabled;
    public string ToggleTip => S.Running && !S.CanStop ? Loc.T("Protege o PC: a app nunca o para") : S.Running ? Loc.T("Parar o serviço (pede confirmação)") : Loc.T("Iniciar o serviço");
    public bool CanChangeMode => S.StartMode is ServiceStartMode.Automatic or ServiceStartMode.Manual or ServiceStartMode.Disabled;
    public string Badge => S.Risk switch
    {
        ServiceRisk.Protected => Loc.T("Protegido"),
        ServiceRisk.Critical => Loc.T("Essencial"),
        _ => S.IsMicrosoft ? "Windows" : Loc.T("Terceiros"),
    };
    Severity Sev => S.Risk switch { ServiceRisk.Protected => Severity.Ok, ServiceRisk.Critical => Severity.Warning, _ => Severity.Info };
    public SolidColorBrush Brush => Palette.For(Sev);
    public SolidColorBrush Soft => Palette.Soft(Sev);
}

/// <summary>Gestor de serviços: parar/iniciar/mudar o arranque com confirmação, admin e Histórico (com Desfazer).</summary>
public partial class MainWindow
{
    List<ServiceInfo> _services = new();
    bool _servicesBusy, _servicesLoaded;

    async Task LoadServicesAsync()
    {
        if (_servicesBusy) return;
        _servicesBusy = _servicesLoaded = true;
        ServicesSummary.Text = Loc.T("A ler os serviços…");
        try
        {
            _services = await ServiceManager.ListAsync();
            ShowServices();
        }
        catch (Exception ex)
        {
            App.Log(ex);
            ServicesSummary.Text = Ui.Error(ex, Loc.T("Não deu para ler os serviços: "));
        }
        finally { _servicesBusy = false; }
    }

    void ShowServices()
    {
        var shown = ServiceManager.Query(_services, ServicesFilter.Text, ServicesRunningOnly.IsChecked == true, ServicesThirdParty.IsChecked == true);
        ServicesList.ItemsSource = shown.Select(s => new ServiceVm(s)).ToList();
        ServicesSummary.Text = Loc.T($"{_services.Count} serviços · {_services.Count(s => s.Running)} a correr · a mostrar {shown.Count}");
        ServicesEmpty.Visibility = shown.Count == 0 && _services.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ServicesFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (ServicesFilterPlaceholder != null) ServicesFilterPlaceholder.Visibility = ServicesFilter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (ServicesList != null && _services.Count > 0) ShowServices();
    }
    async void ServicesRefresh_Click(object sender, RoutedEventArgs e) => await LoadServicesAsync();
    void ServicesConsole_Click(object sender, RoutedEventArgs e) => ServiceManager.OpenServicesConsole();

    async void ServiceToggle_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ServiceVm vm) return;
        var s = vm.S;
        if (s.Running && MessageBox.Show(this, ServiceManager.StopConfirmText(s), Loc.T("Parar serviço"), MessageBoxButton.YesNo,
                s.Risk == ServiceRisk.Critical ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!EnsureAdmin()) return;
        await RunServiceChangeAsync(() => s.Running ? ServiceManager.StopAsync(s) : ServiceManager.StartAsync(s));
    }

    void ServiceMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ServiceVm vm } b) return;
        var menu = new ContextMenu { PlacementTarget = b };
        foreach (var m in new[] { ServiceStartMode.Automatic, ServiceStartMode.Manual, ServiceStartMode.Disabled })
        {
            var item = new MenuItem { Header = ServiceManager.ModeText(m), IsChecked = vm.S.StartMode == m,
                IsEnabled = vm.S.StartMode != m && (m != ServiceStartMode.Disabled || vm.S.CanDisable) };
            item.Click += async (_, _) =>
            {
                var text = Loc.T($"Mudar o arranque de \"{vm.S.DisplayName}\" para {ServiceManager.ModeText(m)}?") +
                           (m == ServiceStartMode.Disabled ? Loc.T("\n\nDesativado, não arranca mesmo que um programa precise dele.") : "") +
                           Loc.T("\n\nDá para desfazer no Histórico.");
                if (MessageBox.Show(this, text, Loc.T("Arranque do serviço"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                if (!EnsureAdmin()) return;
                await RunServiceChangeAsync(() => ServiceManager.SetStartModeAsync(vm.S, m));
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    async Task RunServiceChangeAsync(Func<Task<string>> change)
    {
        try
        {
            var msg = await change();
            await LoadServicesAsync();
            ServicesSummary.Text = msg;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, Ui.Error(ex, ""), "Rigwise", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
