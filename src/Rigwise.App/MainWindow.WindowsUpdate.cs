using System.Windows;
using System.Windows.Media;
using Rigwise.Core;
using Rigwise.Core.Diagnostics;
using Rigwise.Core.Util;

namespace Rigwise.App;

/// <summary>Um conselho (aviso) com a cor da gravidade. Usado pelo Windows Update e pelos serviços.</summary>
public sealed record AdviceVm(string Title, string Detail, Severity Severity)
{
    public SolidColorBrush Brush => Palette.For(Severity);
    public SolidColorBrush Soft => Palette.Soft(Severity);
}

public sealed record UpdateEntryVm(UpdateEntry E)
{
    public string Title => E.Title;
    public string When => E.When.ToString("dd/MM/yyyy HH:mm");
    public string Status => E.Result switch
    {
        UpdateResult.Succeeded => Loc.T("Instalada"),
        UpdateResult.SucceededWithErrors => Loc.T("Instalada com erros"),
        UpdateResult.Failed => Loc.T("Falhou"),
        UpdateResult.Aborted => Loc.T("Cancelada"),
        UpdateResult.InProgress => Loc.T("Em curso"),
        _ => Loc.T("Desconhecido"),
    };
    Severity Sev => E.Result switch
    {
        UpdateResult.Succeeded => Severity.Ok,
        UpdateResult.Failed or UpdateResult.SucceededWithErrors => Severity.Warning,
        _ => Severity.Info,
    };
    public SolidColorBrush Brush => Palette.For(Sev);
    public SolidColorBrush Soft => Palette.Soft(Sev);
}

/// <summary>Centro do Windows Update (só lê; para agir abre as Definições).</summary>
public partial class MainWindow
{
    bool _wuBusy, _wuLoaded;

    async Task LoadWindowsUpdateAsync()
    {
        if (_wuBusy) return;
        _wuBusy = _wuLoaded = true;
        WuRefreshButton.IsEnabled = false;
        WuSummary.Text = Loc.T("A ler o Windows Update…");
        try
        {
            var s = await WindowsUpdateCenter.ReadAsync();
            WuAdvice.ItemsSource = s.Advice.Select(f => new AdviceVm(f.Title, f.Description, f.Severity)).ToList();
            WuHistory.ItemsSource = s.History.Take(40).Select(h => new UpdateEntryVm(h)).ToList();
            WuHistoryEmpty.Visibility = s.History.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            WuHistoryEmpty.Text = s.HistoryRead ? Loc.T("Sem atualizações no histórico.") : Loc.T("Não deu para ler o histórico de atualizações.");
            WuSummary.Text = s.Advice.Any(a => a.Severity >= Severity.Warning)
                ? Loc.T($"{s.Advice.Count(a => a.Severity >= Severity.Warning)} coisa(s) a ver no Windows Update")
                : s.HistoryRead || s.LastSearch != null ? Loc.T("Windows Update em dia ✓") : Loc.T("Não deu para ler o estado do Windows Update.");
            WuDates.Text = Loc.T($"Última procura: {Fmt(s.LastSearch)} · Última instalação: {Fmt(s.LastInstall)} · Reinício pendente: {YesNo(s.RebootPending)}");
            var suspects = await Task.Run(() => WindowsUpdateCenter.CrashSuspects());
            WuCrash.Text = string.Join("\n", suspects.Select(x => $"• {x.Change.Title} → {x.Why}"));
            WuCrashCard.Visibility = suspects.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            WuSummary.Text = Ui.Error(ex, Loc.T("A leitura falhou: "));
        }
        finally
        {
            _wuBusy = false;
            WuRefreshButton.IsEnabled = true;
        }
    }

    static string Fmt(DateTime? d) => d?.ToString("dd/MM/yyyy HH:mm") ?? "—";
    static string YesNo(bool? b) => b switch { true => Loc.T("sim"), false => Loc.T("não"), _ => "—" };

    async void WuRefresh_Click(object sender, RoutedEventArgs e) => await LoadWindowsUpdateAsync();
    void WuOpen_Click(object sender, RoutedEventArgs e) => WindowsUpdateCenter.OpenSettings();
    void WuHistoryOpen_Click(object sender, RoutedEventArgs e) => WindowsUpdateCenter.OpenHistory();
}
