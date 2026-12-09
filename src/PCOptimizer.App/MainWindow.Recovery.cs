using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using PCOptimizer.Core.Recovery;
using PCOptimizer.Core.Storage;
using PCOptimizer.Core.Util;

namespace PCOptimizer.App;

/// <summary>A secção "Recuperar" do espaço em disco: procura ficheiros apagados e copia os escolhidos para a pasta que o utilizador indicar.</summary>
public partial class MainWindow
{
    const int RecoverMaxShown = 500;
    const int PreviewMaxBytes = 16 << 20;

    List<DriveSummary> _recoverDrives = new();
    List<RecoverFileVm> _recoverAll = new();
    RecoverySession? _recoverSession;
    CancellationTokenSource? _recoverCts;
    CancellationTokenSource? _previewCts;
    bool? _trimOn;

    void LoadRecoverDrives()
    {
        var removable = DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Removable && d.IsReady)
            .Select(d => new DriveSummary(d.Name.TrimEnd('\\'), string.IsNullOrWhiteSpace(d.VolumeLabel) ? Loc.T("Disco amovível") : d.VolumeLabel, "USB", "", d.TotalSize, d.AvailableFreeSpace));
        _recoverDrives = _drives.Concat(removable).Where(d => FileRecovery.IsSupportedFileSystem(d.Letter)).ToList();
        RecoverDriveCombo.ItemsSource = _recoverDrives.Select(d => $"{d.Letter}  {d.Label} ({d.Media})").ToList();
        var system = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\');
        RecoverDriveCombo.SelectedIndex = _recoverDrives.Count == 0 ? -1
            : Math.Max(0, _recoverDrives.FindIndex(d => string.Equals(d.Letter, system, StringComparison.OrdinalIgnoreCase)));
        RecoverScanButton.IsEnabled = _recoverDrives.Count > 0;
        if (_recoverDrives.Count == 0) RecoverChanceText.Text = Loc.T("Não há nenhum disco que a app saiba ler (NTFS, FAT32 ou exFAT).");
    }

    void RecoverDrive_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (RecoverChanceText is null || RecoverDriveCombo.SelectedIndex < 0) return;
        var (level, text) = FileRecovery.Chance(_recoverDrives[RecoverDriveCombo.SelectedIndex], _trimOn);
        RecoverChanceText.Text = text;
        RecoverChanceText.Foreground = level switch { RecoveryChance.Good => Palette.Ok, RecoveryChance.Medium => Palette.Warning, _ => Palette.Critical };
    }

    async void RecoverScan_Click(object sender, RoutedEventArgs e)
    {
        if (RecoverDriveCombo.SelectedIndex < 0) return;
        var options = new ScanOptions(RecoverBinCheck.IsChecked == true, RecoverShadowCheck.IsChecked == true, RecoverDiskCheck.IsChecked == true, RecoverDeepCheck.IsChecked == true);
        if (!options.RecycleBin && !options.ShadowCopies && !options.Disk && !options.Deep)
        {
            RecoverStatus.Text = Loc.T("Escolhe pelo menos um sítio onde procurar.");
            return;
        }
        if (!EnsureAdmin()) return;
        var drive = _recoverDrives[RecoverDriveCombo.SelectedIndex];
        _recoverCts = new CancellationTokenSource();
        RecoverScanButton.IsEnabled = false;
        RecoverStopButton.IsEnabled = true;
        RecoverResultsBar.Visibility = Visibility.Collapsed;
        RecoverList.ItemsSource = null;
        RecoverSummary.Text = "";
        ShowPreview(null);
        RecoverStatus.Text = Loc.T("A procurar… (só lê o disco, não muda nada)");
        try
        {
            var progress = new Progress<string>(s => RecoverStatus.Text = s);
            _recoverSession = await FileRecovery.ScanAsync(drive.Letter, options, progress, _recoverCts.Token);
            _recoverAll = _recoverSession.Files.Select(f => new RecoverFileVm(f)).ToList();
            RecoverResultsBar.Visibility = Visibility.Visible;
            ApplyRecoverFilter();
            RecoverStatus.Text = Loc.T($"Pronto em {_recoverSession.Took.TotalSeconds:N0} s.") +
                                 (_recoverSession.ShadowCopies > 0 ? Loc.T($" {_recoverSession.ShadowCopies} cópias de sombra vistas.") : "") +
                                 (_recoverSession.Skipped > 0 ? Loc.T($" {_recoverSession.Skipped} apagados comprimidos, cifrados ou incompletos não são suportados.") : "") +
                                 (_recoverSession.Notes.Count > 0 ? "\n" + string.Join("\n", _recoverSession.Notes) : "");
        }
        catch (OperationCanceledException) { RecoverStatus.Text = Loc.T("Procura parada."); }
        catch (Exception ex) { RecoverStatus.Text = Ui.Error(ex, ""); }
        finally
        {
            RecoverScanButton.IsEnabled = true;
            RecoverStopButton.IsEnabled = false;
        }
    }

    void RecoverStop_Click(object sender, RoutedEventArgs e) => _recoverCts?.Cancel();

    void RecoverFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (RecoverSearchPlaceholder != null) RecoverSearchPlaceholder.Visibility = string.IsNullOrEmpty(RecoverSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (IsLoaded) ApplyRecoverFilter();
    }

    void ApplyRecoverFilter()
    {
        IEnumerable<RecoverFileVm> q = _recoverAll;
        if (RecoverOnlyOkCheck.IsChecked == true) q = q.Where(v => v.File.CanRecover);
        var category = (RecoverCategoryCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        if (Enum.TryParse<FileCategory>(category, out var cat)) q = q.Where(v => v.File.Category == cat);
        var search = RecoverSearchBox.Text.Trim();
        if (search.Length > 0)
            q = q.Where(v => v.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) || v.File.Folder.Contains(search, StringComparison.CurrentCultureIgnoreCase));
        q = ((RecoverSortCombo.SelectedItem as ComboBoxItem)?.Tag as string) switch
        {
            "name" => q.OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase),
            "size" => q.OrderByDescending(v => v.File.Size),
            "date" => q.OrderByDescending(v => v.File.Deleted),
            _ => q.OrderByDescending(v => v.File.Relevance),
        };
        var matches = q.ToList();
        var shown = matches.Take(RecoverMaxShown).ToList();
        // o que deixou de estar visível deixa de estar selecionado: nunca se recupera o que não se está a ver
        var visible = shown.ToHashSet();
        foreach (var v in _recoverAll.Where(v => v.IsSelected && !visible.Contains(v))) v.IsSelected = false;
        RecoverList.ItemsSource = shown;

        var ok = _recoverAll.Count(v => v.File.State == RecoveryState.Intact);
        var partial = _recoverAll.Count(v => v.File.State == RecoveryState.Partial);
        var bySource = _recoverAll.GroupBy(v => v.File.Source).ToDictionary(g => g.Key, g => g.Count());
        RecoverSummary.Text = Loc.T($"{_recoverAll.Count} ficheiros apagados · {ok} recuperáveis · {partial} parciais · {_recoverAll.Count - ok - partial} já sem dados.") +
                              Loc.T($"\nReciclagem: {bySource.GetValueOrDefault(FileSource.RecycleBin)} · Cópias de sombra: {bySource.GetValueOrDefault(FileSource.ShadowCopy)} · Disco: {bySource.GetValueOrDefault(FileSource.Disk)} · Procura profunda: {bySource.GetValueOrDefault(FileSource.DeepScan)}") +
                              (matches.Count > shown.Count ? Loc.T($"\nA mostrar {shown.Count} de {matches.Count}; usa a pesquisa ou os filtros para ver os outros.") : "");
        UpdateRecoverSelection();
    }

    void RecoverRow_Click(object sender, RoutedEventArgs e) => UpdateRecoverSelection();

    void RecoverSelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (RecoverList.ItemsSource is not List<RecoverFileVm> shown) return;
        // se já estão todos escolhidos, o botão tira a escolha
        var all = shown.Where(v => v.CanSelect).All(v => v.IsSelected);
        foreach (var v in shown) v.IsSelected = !all;
        UpdateRecoverSelection();
    }

    void UpdateRecoverSelection()
    {
        var picked = _recoverAll.Where(v => v.IsSelected).ToList();
        RecoverRunButton.IsEnabled = picked.Count > 0;
        RecoverRunButton.Content = picked.Count > 0
            ? Loc.T($"♻ Recuperar {picked.Count} selecionados ({SystemInfo.FormatBytes(picked.Sum(v => v.File.Size))})…")
            : Loc.T("♻ Recuperar selecionados…");
    }

    // ---------------- pré-visualização ----------------

    async void RecoverRow_Select(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RecoverFileVm vm }) await ShowPreviewAsync(vm);
    }

    void ShowPreview(RecoverFileVm? vm)
    {
        RecoverPreviewImage.Source = null;
        RecoverPreviewImage.Visibility = Visibility.Collapsed;
        RecoverPreviewText.Text = vm?.Details ?? Loc.T("Clica num ficheiro para ver a pré-visualização e confirmar se está inteiro.");
        RecoverPreviewIntegrity.Text = "";
    }

    async Task ShowPreviewAsync(RecoverFileVm vm)
    {
        _previewCts?.Cancel();
        var cts = _previewCts = new CancellationTokenSource();
        ShowPreview(vm);
        var f = vm.File;
        if (_recoverSession is null || f.State is RecoveryState.Overwritten or RecoveryState.Trimmed) return; // o conteúdo já não é o do ficheiro
        try
        {
            RecoverPreviewIntegrity.Text = Loc.T("A ler…");
            var bytes = await FileRecovery.ReadPreviewAsync(_recoverSession, f, PreviewMaxBytes, cts.Token);
            if (cts.IsCancellationRequested) return;

            // com o ficheiro todo dá para confirmar a estrutura; com só o início (ficheiro grande) não
            if (bytes.Length == f.Size)
            {
                f.Integrity = FileIntegrityCheck.Check(new MemoryStream(bytes), f.Extension);
                vm.RefreshIntegrity();
            }
            RecoverPreviewIntegrity.Text = vm.IntegrityText.Length == 0 ? "" : "● " + vm.IntegrityText;
            RecoverPreviewIntegrity.Foreground = vm.IntegrityBrush;

            if (f.Extension is ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" && bytes.Length == f.Size)
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 480;
                image.StreamSource = new MemoryStream(bytes);
                image.EndInit();
                image.Freeze();
                RecoverPreviewImage.Source = image;
                RecoverPreviewImage.Visibility = Visibility.Visible;
            }
            else if (FileIntegrityCheck.TextPreview(bytes, f.Extension) is { } text)
                RecoverPreviewText.Text = vm.Details + "\n\n" + text;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (!cts.IsCancellationRequested)
        {
            RecoverPreviewIntegrity.Text = Loc.T("Sem pré-visualização.");
            RecoverPreviewIntegrity.Foreground = Palette.Muted;
            Debug.WriteLine(ex);
        }
    }

    // ---------------- recuperar ----------------

    async void RecoverRun_Click(object sender, RoutedEventArgs e)
    {
        var picked = _recoverAll.Where(v => v.IsSelected).Select(v => v.File).ToList();
        if (picked.Count == 0 || _recoverSession is null) return;
        var session = _recoverSession;
        var raw = picked.Any(f => f.SourcePath == null);
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = raw ? Loc.T($"Para onde copiar os ficheiros? (Tem de ser noutro disco que não {session.Drive})") : Loc.T("Para onde copiar os ficheiros?"),
        };
        if (dialog.ShowDialog(this) != true) return;
        var partial = picked.Count(f => f.State == RecoveryState.Partial);
        var text = Loc.T($"Copiar {picked.Count} ficheiros ({SystemInfo.FormatBytes(picked.Sum(f => f.Size))}) para:\n{dialog.FolderName}\n\nO disco {session.Drive} só é lido, não é alterado.") +
                   (partial > 0 ? Loc.T($"\n\n{partial} são parciais: podem abrir estragados.") : "");
        if (!Confirm(text)) return;

        _recoverCts = new CancellationTokenSource();
        RecoverRunButton.IsEnabled = false;
        RecoverScanButton.IsEnabled = false;
        RecoverStopButton.IsEnabled = true;
        try
        {
            var progress = new Progress<string>(s => RecoverStatus.Text = s);
            var report = await FileRecovery.RecoverAsync(session, picked, dialog.FolderName, RecoverKeepFoldersCheck.IsChecked == true, progress, _recoverCts.Token);
            foreach (var v in _recoverAll) v.RefreshIntegrity();
            RecoverStatus.Text = Loc.T($"✓ {report.Recovered.Count} ficheiros recuperados para {report.Folder}") +
                                 (report.Verified > 0 ? Loc.T($" · {report.Verified} com a estrutura completa") : "") +
                                 (report.Damaged > 0 ? Loc.T($" · {report.Damaged} parecem estragados") : "") +
                                 (report.Failed > 0 ? Loc.T($" · {report.Failed} falharam") : "");
            if (report.Recovered.Count > 0) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{report.Folder}\"") { UseShellExecute = true });
        }
        catch (OperationCanceledException) { RecoverStatus.Text = Loc.T("Recuperação parada. O que já estava copiado ficou na pasta."); }
        catch (Exception ex) { RecoverStatus.Text = Ui.Error(ex, ""); }
        finally
        {
            RecoverScanButton.IsEnabled = true;
            RecoverStopButton.IsEnabled = false;
            UpdateRecoverSelection();
        }
    }
}
