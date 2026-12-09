using System.IO;
using System.Windows;
using PCOptimizer.Core.Storage;
using PCOptimizer.Core.Util;

namespace PCOptimizer.App;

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
