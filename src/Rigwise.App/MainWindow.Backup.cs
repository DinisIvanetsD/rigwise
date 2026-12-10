using System.IO;
using System.Windows;
using System.Windows.Controls;
using Rigwise.Core.Storage;
using Rigwise.Core.Util;

namespace Rigwise.App;

/// <summary>O cartão "Cópia de segurança" das Definições.</summary>
public partial class MainWindow
{
    CancellationTokenSource? _backupCts;

    List<string> BackupFolders => S.BackupFolders.Count > 0 ? S.BackupFolders : Backup.DefaultFolders();

    void LoadBackupCard()
    {
        BackupFoldersText.Text = Loc.T("Pastas: ") + string.Join(" · ", BackupFolders.Select(f => Path.GetFileName(f.TrimEnd('\\')) is { Length: > 0 } n ? n : f));
        BackupDestinationText.Text = S.BackupDestination is { } d ? Loc.T("Destino: ") + d : Loc.T("Escolhe um destino (de preferência outro disco ou uma pen USB).");
        BackupRunButton.IsEnabled = S.BackupDestination != null;
        BackupStatus.Text = S.LastBackup is { } last ? Loc.T($"Última cópia: {last:g}") : "";
        if (BackupHourCombo.Items.Count == 0)
        {
            foreach (var dow in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday })
                BackupDayCombo.Items.Add(new ComboBoxItem { Content = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.GetDayName(dow), Tag = dow });
            BackupDayCombo.SelectedIndex = 6;
            for (var h = 0; h < 24; h++) BackupHourCombo.Items.Add(new ComboBoxItem { Content = $"{h:00}:00", Tag = h });
            BackupHourCombo.SelectedIndex = 20;
        }
        _ = RefreshBackupScheduleAsync();
    }

    async Task RefreshBackupScheduleAsync()
    {
        try
        {
            var info = await BackupSchedule.ReadAsync();
            BackupUnscheduleButton.Visibility = info?.Exists == true ? Visibility.Visible : Visibility.Collapsed;
            BackupScheduleStatus.Text = info is null ? Loc.T("Não deu para ler as Tarefas Agendadas.")
                : !info.Exists ? Loc.T("Sem agendamento.")
                : info.Enabled == false ? Loc.T("A tarefa existe mas está desativada nas Tarefas Agendadas.")
                : Loc.T($"Próxima cópia: {(info.NextRun is DateTime n ? n.ToString("g") : "—")}") + BackupSchedule.LastRunText(info);
            if (info is { Exists: false } && S.BackupScheduledFrequency != null) { S.BackupScheduledFrequency = null; S.Save(); }
        }
        catch (Exception ex) { App.Log(ex); }
    }

    void BackupFreq_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (BackupDayCombo is null) return;
        BackupDayCombo.Visibility = (BackupFreqCombo.SelectedItem as ComboBoxItem)?.Tag as string == "Weekly" ? Visibility.Visible : Visibility.Collapsed;
    }

    async void BackupSchedule_Click(object sender, RoutedEventArgs e)
    {
        if (S.BackupDestination is null)
        {
            BackupScheduleStatus.Text = Loc.T("Escolhe primeiro o destino da cópia.");
            return;
        }
        var freq = (BackupFreqCombo.SelectedItem as ComboBoxItem)?.Tag as string == "Daily" ? BackupFrequency.Daily : BackupFrequency.Weekly;
        var day = (BackupDayCombo.SelectedItem as ComboBoxItem)?.Tag is DayOfWeek d ? d : DayOfWeek.Sunday;
        var hour = (BackupHourCombo.SelectedItem as ComboBoxItem)?.Tag is int h ? h : 20;
        var at = new TimeOnly(hour, 0);
        if (!Confirm(Loc.T($"Agendar a cópia de segurança {BackupSchedule.Describe(freq, day, at)}?\n\nFica nas Tarefas Agendadas do Windows. Dá para desfazer no Histórico."))) return;
        try
        {
            BackupScheduleStatus.Text = await BackupSchedule.CreateAsync(freq, day, at);
            S.BackupScheduledFrequency = freq;
            S.Save();
            await RefreshBackupScheduleAsync();
        }
        catch (Exception ex) { BackupScheduleStatus.Text = Ui.Error(ex, ""); }
    }

    async void BackupUnschedule_Click(object sender, RoutedEventArgs e)
    {
        if (!Confirm(Loc.T("Apagar o agendamento da cópia de segurança? As cópias já feitas ficam no destino."))) return;
        try
        {
            BackupScheduleStatus.Text = await BackupSchedule.RemoveAsync();
            S.BackupScheduledFrequency = null;
            S.Save();
            BackupUnscheduleButton.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) { BackupScheduleStatus.Text = Ui.Error(ex, ""); }
    }

    void BackupFolders_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Loc.T("Pastas a copiar"), Multiselect = true };
        if (dialog.ShowDialog(this) != true || dialog.FolderNames.Length == 0) return;
        S.BackupFolders = dialog.FolderNames.ToList();
        S.Save();
        LoadBackupCard();
    }

    void BackupDestination_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Loc.T("Para onde copiar?") };
        if (dialog.ShowDialog(this) != true) return;
        S.BackupDestination = dialog.FolderName;
        S.Save();
        LoadBackupCard();
    }

    async void BackupRun_Click(object sender, RoutedEventArgs e)
    {
        if (_backupCts != null) { _backupCts.Cancel(); return; } // o botão vira "Parar" enquanto corre
        var folders = BackupFolders;
        var destination = S.BackupDestination!;
        if (folders.Any(f => Backup.SameDrive(f, destination)) &&
            !Confirm(Loc.T("O destino está no mesmo disco de uma das pastas. Se esse disco avariar, perdes o original e a cópia.\n\nCopiar mesmo assim?")))
            return;

        _backupCts = new CancellationTokenSource();
        BackupRunButton.Content = Loc.T("■  Parar");
        BackupStatus.Text = Loc.T("A copiar…");
        try
        {
            var progress = new Progress<string>(s => BackupStatus.Text = s);
            var ct = _backupCts.Token;
            var r = await Task.Run(() => Backup.Run(folders, destination, progress, ct), ct);
            S.LastBackup = DateTime.Now;
            S.Save();
            BackupStatus.Text = Loc.T($"✓ {r.Copied} ficheiros copiados ({SystemInfo.FormatBytes(r.Bytes)}), {r.Unchanged} já estavam iguais") +
                                (r.Failed > 0 ? Loc.T($" · {r.Failed} em uso ou sem permissão") : "");
        }
        catch (OperationCanceledException) { BackupStatus.Text = Loc.T("Cópia parada. O que já foi copiado fica no destino."); }
        catch (Exception ex) { BackupStatus.Text = Ui.Error(ex, ""); }
        finally
        {
            _backupCts = null;
            BackupRunButton.Content = Loc.T("▶  Copiar agora");
        }
    }
}
