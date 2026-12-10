using System.IO;
using System.Windows;
using System.Windows.Media;
using Rigwise.Core;
using Rigwise.Core.Reports;
using Rigwise.Core.Util;

namespace Rigwise.App;

public sealed record PcEntryVm(PcEntry E)
{
    public string Id => E.Inv.Id;
    public string Title => E.Inv.Label;
    public string Detail => string.Join(" · ", new[]
    {
        E.Inv.Os, E.Inv.Cpu, E.Inv.Gpu, E.Inv.RamGb is double r ? $"{r:N0} GB RAM" : null,
        E.Inv.DiskTotalGb is double t ? Loc.T($"{E.Inv.DiskFreeGb ?? 0:N0}/{t:N0} GB livres") : null,
    }.Where(x => !string.IsNullOrEmpty(x)));
    public string When => Loc.T($"Inventário de {E.Inv.Generated:dd/MM/yyyy} · {E.Inv.Apps} programas · segurança {(E.Inv.SecurityScore?.ToString() ?? "—")}/100");
    public string Flags => string.Join(" · ", E.Flags);
    public Visibility FlagsVisibility => E.Flags.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    public SolidColorBrush FlagBrush => Palette.For(Severity.Warning);
}

/// <summary>Inventário completo (HTML/JSON; PDF pelo browser) e Multi-PC (só importa ficheiros, sem controlo remoto).</summary>
public partial class MainWindow
{
    CancellationTokenSource? _inventoryCts;
    (string Html, string Json)? _lastInventory;
    bool _pcsLoaded;

    async void InventoryCreate_Click(object sender, RoutedEventArgs e)
    {
        if (_inventoryCts != null) { _inventoryCts.Cancel(); return; }
        _inventoryCts = new CancellationTokenSource();
        InventoryCreateButton.Content = Loc.T("Cancelar");
        InventoryOpenPanel.Visibility = Visibility.Collapsed;
        InventoryStatus.Text = Loc.T("A recolher o inventário (pode demorar um minuto: lê os programas instalados)…");
        try
        {
            var label = InventoryLabel.Text;
            var ct = _inventoryCts.Token;
            var inv = await Task.Run(() => Inventory.CollectAsync(label, AppVersion, _healthScore, ct), ct);
            _lastInventory = await Task.Run(() => Inventory.Save(inv), ct);
            MultiPc.Add(inv); // este PC entra logo na lista
            InventoryStatus.Text = Loc.T($"✓ Guardado em {ReportBuilder.Folder}. Sem nome de utilizador, nome do PC, números de série, MAC nem IP.");
            InventoryOpenPanel.Visibility = Visibility.Visible;
            LoadPcs();
        }
        catch (OperationCanceledException) { InventoryStatus.Text = Loc.T("Cancelado."); }
        catch (Exception ex)
        {
            App.Log(ex);
            InventoryStatus.Text = Ui.Error(ex, Loc.T("Não deu para criar o inventário: "));
        }
        finally
        {
            _inventoryCts = null;
            InventoryCreateButton.Content = Loc.T("Criar inventário");
        }
    }

    void InventoryOpen_Click(object sender, RoutedEventArgs e) { if (_lastInventory is { } p) Shell.Open(p.Html); }
    void InventoryFolder_Click(object sender, RoutedEventArgs e) { if (_lastInventory is { } p) Shell.Open("explorer.exe", $"/select,\"{p.Json}\""); }

    void LoadPcs()
    {
        _pcsLoaded = true;
        try
        {
            var list = MultiPc.Compare(MultiPc.LoadAll(), DateTime.Now);
            PcsList.ItemsSource = list.Select(x => new PcEntryVm(x)).ToList();
            PcsSummary.Text = list.Count == 0
                ? Loc.T("Ainda não há PCs. Cria o inventário aqui e importa o JSON criado noutros PCs.")
                : Loc.T($"{list.Count} PC(s) · {list.Count(x => x.Flags.Count > 0)} com algo a ver");
        }
        catch (Exception ex)
        {
            App.Log(ex);
            PcsSummary.Text = Ui.Error(ex, Loc.T("Não deu para ler a lista de PCs: "));
        }
    }

    void PcsImport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.T("Importar inventário de outro PC"),
            Filter = Loc.T("Inventário do Rigwise|*.json"),
            Multiselect = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        var results = new List<string>();
        foreach (var f in dlg.FileNames)
        {
            try
            {
                var (outcome, inv) = MultiPc.Import(f);
                var name = Path.GetFileName(f);
                results.Add(outcome switch
                {
                    ImportOutcome.Added => Loc.T($"✓ {inv!.Label} adicionado"),
                    ImportOutcome.Updated => Loc.T($"✓ {inv!.Label} atualizado"),
                    ImportOutcome.Older => Loc.T($"{name}: já tens um inventário mais recente deste PC"),
                    ImportOutcome.TooBig => Loc.T($"{name}: grande demais para ser um inventário"),
                    _ => Loc.T($"{name}: não é um inventário do Rigwise"),
                });
            }
            catch (Exception ex) { results.Add($"{Path.GetFileName(f)}: {ex.Message}"); }
        }
        LoadPcs();
        PcsImportResult.Text = string.Join("\n", results);
    }

    void PcsRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PcEntryVm vm) return;
        if (!Confirm(Loc.T($"Tirar \"{vm.Title}\" da lista? Só apaga a cópia guardada aqui; o ficheiro original fica."))) return;
        MultiPc.Remove(vm.Id);
        LoadPcs();
    }
}
