using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rigwise.Core;
using Rigwise.Core.Maintenance;
using Rigwise.Core.Util;

namespace Rigwise.App;

public sealed record NotificationVm(NotificationEntry E)
{
    public string Title => E.Title;
    public string Text => E.Text;
    public string Tab => E.Tab;
    public string Meta => $"{E.When:dd/MM HH:mm} · {NotifyCategory.Name(E.Category)}";
    public string Status => NotificationCenter.DecisionText(E.Decision);
    Severity Sev => E.Decision != NotifyDecision.Show ? Severity.Info : E.Important ? Severity.Warning : Severity.Ok;
    public SolidColorBrush Brush => Palette.For(Sev);
    public SolidColorBrush Soft => Palette.Soft(Sev);
}

public sealed record NotifyCategoryVm(string Key, string Name, bool On);

/// <summary>Aba Notificações: o registo dos avisos e quando o Rigwise fica calado.</summary>
public partial class MainWindow
{
    bool _notificationsLoaded, _notifyPrefsLoading;

    void LoadNotifications()
    {
        _notificationsLoaded = true;
        _notifyPrefsLoading = true;
        try
        {
            NotifyGamingCheck.IsChecked = S.QuietWhileGaming;
            NotifyQuietCheck.IsChecked = S.QuietHours;
            if (NotifyQuietFrom.Items.Count == 0)
            {
                var hours = Enumerable.Range(0, 24).Select(h => $"{h:00}:00").ToList();
                NotifyQuietFrom.ItemsSource = hours;
                NotifyQuietTo.ItemsSource = hours;
            }
            NotifyQuietFrom.SelectedIndex = Math.Clamp(S.QuietFrom, 0, 23);
            NotifyQuietTo.SelectedIndex = Math.Clamp(S.QuietTo, 0, 23);
            NotifyCategoryList.ItemsSource = NotifyCategory.All
                .Select(c => new NotifyCategoryVm(c, NotifyCategory.Name(c), !S.MutedNotifyCategories.Contains(c))).ToList();
        }
        finally { _notifyPrefsLoading = false; }

        var log = NotificationCenter.Load();
        NotifyList.ItemsSource = log.Select(e => new NotificationVm(e)).ToList();
        NotifySummary.Text = log.Count == 0 ? Loc.T("Ainda não houve avisos.")
            : !S.Notifications ? Loc.T($"{log.Count} avisos recentes · as notificações estão desligadas nas Definições")
            : Loc.T($"{log.Count} avisos recentes");
    }

    void NotifyPrefs_Changed(object sender, RoutedEventArgs e)
    {
        if (_notifyPrefsLoading) return;
        S.QuietWhileGaming = NotifyGamingCheck.IsChecked == true;
        S.QuietHours = NotifyQuietCheck.IsChecked == true;
        S.Save();
    }

    void NotifyQuiet_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_notifyPrefsLoading || NotifyQuietFrom.SelectedIndex < 0 || NotifyQuietTo.SelectedIndex < 0) return;
        S.QuietFrom = NotifyQuietFrom.SelectedIndex;
        S.QuietTo = NotifyQuietTo.SelectedIndex;
        S.Save();
    }

    void NotifyCategory_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string key } cb) return;
        if (cb.IsChecked == true) S.MutedNotifyCategories.Remove(key);
        else S.MutedNotifyCategories.Add(key);
        S.Save();
    }

    void NotifyClear_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, Loc.T("Apagar a lista de avisos recentes? As definições ficam como estão."), "Rigwise",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        NotificationCenter.Clear();
        LoadNotifications();
    }

    void NotifyOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tab }) return;
        _balloonTab = tab;
        OpenBalloonTarget();
    }
}
