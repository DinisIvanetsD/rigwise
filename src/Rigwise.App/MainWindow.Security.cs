using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rigwise.Core;
using Rigwise.Core.Security;
using Rigwise.Core.Util;

namespace Rigwise.App;

/// <summary>Um item do Centro de segurança. A cor vem do estado (protegido/risco/incompatível/desconhecido).</summary>
public sealed record SecurityItemVm(string Title, string Detail, string? Advice, ProtectionState State)
{
    static Severity Sev(ProtectionState s) => s switch
    {
        ProtectionState.Protected => Severity.Ok,
        ProtectionState.AtRisk => Severity.Critical,
        ProtectionState.NeedsAdmin => Severity.Warning,
        _ => Severity.Info, // NotSupported, Unknown
    };

    public string Status => State switch
    {
        ProtectionState.Protected => Loc.T("Protegido"),
        ProtectionState.AtRisk => Loc.T("Em risco"),
        ProtectionState.NotSupported => Loc.T("Incompatível"),
        ProtectionState.NeedsAdmin => Loc.T("Precisa de admin"),
        _ => Loc.T("Desconhecido"),
    };
    public SolidColorBrush StatusBrush => Palette.For(Sev(State));
    public SolidColorBrush StatusSoft => Palette.Soft(Sev(State));
    public Visibility AdviceVisibility => string.IsNullOrEmpty(Advice) ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>Centro de segurança (só leitura) e pontos de restauro.</summary>
public partial class MainWindow
{
    bool _securityBusy, _securityLoaded;

    async Task LoadSecurityAsync()
    {
        if (_securityBusy) return;
        _securityBusy = true;
        _securityLoaded = true;
        SecurityRefreshButton.IsEnabled = false;
        SecuritySummary.Text = Loc.T("A verificar…");
        try
        {
            var report = await SecurityCenter.ReadAsync();
            SecurityChecks.ItemsSource = report.Items
                .Select(i => new SecurityItemVm(i.Name, i.Detail, i.Advice, i.State)).ToList();
            var risk = report.Items.Count(i => i.State == ProtectionState.AtRisk);
            SecuritySummary.Text = report.Score is int s
                ? (risk == 0 ? Loc.T($"Segurança: {s}/100 · tudo protegido") : Loc.T($"Segurança: {s}/100 · {risk} em risco"))
                : Loc.T("Não deu para ler o estado de segurança.");
            _ = RefreshRestoreSummaryAsync();
        }
        catch (Exception ex)
        {
            App.Log(ex);
            SecuritySummary.Text = Ui.Error(ex, Loc.T("A verificação falhou: "));
        }
        finally
        {
            SecurityRefreshButton.IsEnabled = true;
            _securityBusy = false;
        }
    }

    async void SecurityRefresh_Click(object sender, RoutedEventArgs e)
    {
        _securityLoaded = false;
        await LoadSecurityAsync();
    }

    async Task RefreshRestoreSummaryAsync()
    {
        try
        {
            var pts = await RestorePoints.ListAsync();
            if (pts.Count == 0) return;
            var last = pts[0];
            RestoreSummary.Text = Loc.T($"{pts.Count} ponto(s) de restauro. O mais recente: {last.When:dd/MM/yyyy HH:mm} — {last.Description}");
        }
        catch (Exception ex) { App.Log(ex); }
    }

    async void RestoreCreate_Click(object sender, RoutedEventArgs e)
    {
        if (!Admin.IsElevated)
        {
            if (MessageBox.Show(this, Loc.T("Criar um ponto de restauro precisa de administrador. Reabrir a app como administrador?"),
                    "Rigwise", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes && Admin.RestartElevated())
                Close();
            return;
        }
        if (MessageBox.Show(this, Loc.T("Criar um ponto de restauro do sistema agora?"), "Rigwise",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (sender is Button b) b.IsEnabled = false;
        try
        {
            var msg = await RestorePoints.CreateAsync(Loc.T("Ponto manual (Rigwise)"));
            MessageBox.Show(this, msg, "Rigwise");
            await RefreshRestoreSummaryAsync();
        }
        catch (Exception ex) { MessageBox.Show(this, Ui.Error(ex, ""), "Rigwise", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { if (sender is Button bt) bt.IsEnabled = true; }
    }

    void RestoreOpen_Click(object sender, RoutedEventArgs e) => RestorePoints.OpenRestoreUi();
}
