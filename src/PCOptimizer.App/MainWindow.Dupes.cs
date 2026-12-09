using System.IO;
using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Core.Storage;
using PCOptimizer.Core.Util;

namespace PCOptimizer.App;

/// <summary>"Duplicados e grandes" do espaço em disco: acha ficheiros repetidos ou grandes e esquecidos e envia os escolhidos para a Reciclagem.</summary>
public partial class MainWindow
{
    const long DupesMinSize = 1 << 20;
    const long LargeMinSize = 100L << 20;
    List<DupeRowVm> _dupeRows = new();
    CancellationTokenSource? _dupesCts;
    string _dupesMode = "dupes";

    void LoadDupesWhere()
    {
        DupesWhereCombo.ItemsSource = new[] { Loc.T("A minha pasta de utilizador") }.Concat(_drives.Select(d => $"{d.Letter}\\  {d.Label}")).ToList();
        DupesWhereCombo.SelectedIndex = 0;
    }

    IEnumerable<string> DupesRoots() => DupesWhereCombo.SelectedIndex <= 0
        ? [Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)]
        : [_drives[DupesWhereCombo.SelectedIndex - 1].Root];

    void DupesMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (DupesAutoButton is null) return;
        _dupesMode = (DupesModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "dupes";
        DupesAutoButton.Visibility = _dupesMode == "dupes" ? Visibility.Visible : Visibility.Collapsed;
        DupesBar.Visibility = Visibility.Collapsed;
        DupesList.ItemsSource = null;
        DupesStatus.Text = "";
    }

    void DupesStop_Click(object sender, RoutedEventArgs e) => _dupesCts?.Cancel();

    async void DupesScan_Click(object sender, RoutedEventArgs e)
    {
        var mode = _dupesMode;
        var roots = DupesRoots().ToList();
        _dupesCts = new CancellationTokenSource();
        var ct = _dupesCts.Token;
        DupesScanButton.IsEnabled = false;
        DupesStopButton.IsEnabled = true;
        DupesBar.Visibility = Visibility.Collapsed;
        DupesList.ItemsSource = null;
        DupesStatus.Text = Loc.T("A procurar… (só lê, não muda nada)");
        var progress = new Progress<string>(s => DupesStatus.Text = s);
        try
        {
            if (mode == "dupes")
            {
                var groups = await Task.Run(() => DuplicateFinder.FindDuplicates(roots, DupesMinSize, progress, ct), ct);
                _dupeRows = groups.Take(300).SelectMany(g => g.Files.Select(f => new DupeRowVm { Group = g, File = f })
                    .Prepend(new DupeRowVm { Header = Loc.T($"{g.Files.Count} cópias de {SystemInfo.FormatBytes(g.Size)} · {SystemInfo.FormatBytes(g.Wasted)} a mais") })).ToList();
                DupesSummary.Text = groups.Count == 0
                    ? Loc.T("Não há ficheiros repetidos com mais de 1 MB aqui. 🎉")
                    : Loc.T($"{groups.Count} grupos · {SystemInfo.FormatBytes(groups.Sum(g => g.Wasted))} a mais. Escolhe o que apagar: fica sempre pelo menos uma cópia.");
            }
            else
            {
                var files = await Task.Run(() => DuplicateFinder.LargeOldFiles(roots, LargeMinSize, 365, 200, ct), ct);
                _dupeRows = files.Select(f => new DupeRowVm { File = f }).ToList();
                DupesSummary.Text = files.Count == 0
                    ? Loc.T("Não há ficheiros grandes (100 MB ou mais) sem alterações há mais de um ano. 🎉")
                    : Loc.T($"{files.Count} ficheiros grandes sem alterações há mais de um ano · {SystemInfo.FormatBytes(files.Sum(f => f.Size))} no total. Revê com cuidado: podem ser coisas que queres guardar.");
            }
            DupesList.ItemsSource = _dupeRows;
            DupesBar.Visibility = Visibility.Visible;
            DupesStatus.Text = "";
            UpdateDupesSelection();
        }
        catch (OperationCanceledException) { DupesStatus.Text = Loc.T("Procura parada."); }
        catch (Exception ex) { DupesStatus.Text = Ui.Error(ex, ""); }
        finally
        {
            DupesScanButton.IsEnabled = true;
            DupesStopButton.IsEnabled = false;
        }
    }

    /// <summary>Em cada grupo escolhe todas as cópias menos a mais antiga.</summary>
    void DupesAuto_Click(object sender, RoutedEventArgs e)
    {
        foreach (var g in _dupeRows.Where(r => r.IsFile).GroupBy(r => r.Group))
            foreach (var (row, i) in g.Select((r, i) => (r, i))) row.IsSelected = i > 0;
        UpdateDupesSelection();
    }

    void DupeRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DupeRowVm row } && row.Group != null)
        {
            // nunca deixa escolher todas as cópias de um grupo: tem de ficar uma
            var all = _dupeRows.Where(r => r.Group == row.Group);
            if (all.All(r => r.IsSelected))
            {
                row.IsSelected = false;
                DupesStatus.Text = Loc.T("Tem de ficar pelo menos uma cópia de cada ficheiro.");
            }
        }
        UpdateDupesSelection();
    }

    void UpdateDupesSelection()
    {
        var picked = _dupeRows.Where(r => r.IsFile && r.IsSelected).ToList();
        DupesDeleteButton.IsEnabled = picked.Count > 0;
        DupesDeleteButton.Content = picked.Count > 0
            ? Loc.T($"🗑 Enviar {picked.Count} para a Reciclagem ({SystemInfo.FormatBytes(picked.Sum(r => r.File!.Size))})")
            : Loc.T("🗑 Enviar para a Reciclagem");
    }

    async void DupesDelete_Click(object sender, RoutedEventArgs e)
    {
        var picked = _dupeRows.Where(r => r.IsFile && r.IsSelected).ToList();
        if (picked.Count == 0) return;
        var size = SystemInfo.FormatBytes(picked.Sum(r => r.File!.Size));
        if (!Confirm(Loc.T($"Enviar {picked.Count} ficheiros ({size}) para a Reciclagem?\n\nDá para os repor de lá enquanto não esvaziares a Reciclagem."))) return;
        DupesDeleteButton.IsEnabled = false;
        try
        {
            var (bytes, items, failed) = _dupesMode == "dupes"
                ? await Task.Run(() => DuplicateFinder.RecycleDuplicates(picked.GroupBy(r => r.Group!)
                    .Select(g => (g.Key, (IReadOnlyList<FoundFile>)g.Select(r => r.File!).ToList())).ToList()))
                : await Task.Run(() => DuplicateFinder.RecycleFiles(picked.Select(r => r.File!).ToList()));
            DupesStatus.Text = Loc.T($"✓ {items} ficheiros na Reciclagem ({SystemInfo.FormatBytes(bytes)} libertados quando a esvaziares)") +
                               (failed > 0 ? Loc.T($" · {failed} não deu (em uso ou protegidos)") : "");
            // tira da lista o que já não existe e os grupos que ficaram com uma cópia só
            _dupeRows = _dupeRows.Where(r => !r.IsFile || File.Exists(r.Path)).ToList();
            var live = _dupeRows.Where(r => r.IsFile && r.Group != null).GroupBy(r => r.Group).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
            _dupeRows = _dupeRows.Where(r => !r.IsFile || r.Group == null || live.Contains(r.Group)).ToList();
            // o título de um grupo que desapareceu fica sem ficheiros a seguir
            _dupeRows = _dupeRows.Where((r, i) => !r.IsHeader || (i + 1 < _dupeRows.Count && _dupeRows[i + 1].IsFile)).ToList();
            DupesList.ItemsSource = null;
            DupesList.ItemsSource = _dupeRows;
            await LoadDrivesAsync();
        }
        catch (Exception ex) { DupesStatus.Text = Ui.Error(ex, ""); }
        finally { UpdateDupesSelection(); }
    }
}
