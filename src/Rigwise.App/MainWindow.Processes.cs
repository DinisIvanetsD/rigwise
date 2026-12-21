using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Rigwise.Core.Monitoring;
using Rigwise.Core.Util;

namespace Rigwise.App;

public sealed class ProcessRowVm(ProcessRow row) : Observable
{
    ProcessRow _row = row;

    public ProcessRow Row
    {
        get => _row;
        set
        {
            if (_row == value) return;
            _row = value;
            Raise(""); // todas as propriedades vêm da linha
        }
    }

    /// <summary>Passa as linhas novas para os cartões que já existem: recriá-los de 3 em 3 s congelava a janela.</summary>
    public static void Sync(ObservableCollection<ProcessRowVm> view, IReadOnlyList<ProcessRow> rows)
    {
        while (view.Count > rows.Count) view.RemoveAt(view.Count - 1);
        for (var i = 0; i < rows.Count; i++)
            if (i < view.Count) view[i].Row = rows[i];
            else view.Add(new ProcessRowVm(rows[i]));
    }

    public string Name => Row.Name;
    public string Detail => $"PID {Row.Pid}" + (Row.Threads > 0 ? $" · {Row.Threads} threads" : "") + (Row.Started is DateTime s ? Loc.T($" · desde {s:dd/MM HH:mm}") : "");
    public string PathText => Row.Path ?? Loc.T("Caminho protegido pelo Windows");
    public string Cpu => $"{Row.CpuPercent:N1}%";
    public string Ram => $"{Row.MemoryMb:N0} MB";
    public bool CanEnd => Row.CanEnd;
    public bool HasPath => Row.Path != null;
    public string EndTip => Row.CanEnd ? Loc.T("Terminar este processo (pede confirmação)") : Loc.T("Processo do Windows: não se termina");
}

/// <summary>Gestor de processos: por PID, atualiza a cada 3 s enquanto a aba está aberta.</summary>
public partial class MainWindow
{
    DispatcherTimer? _processTimer;
    List<ProcessRow> _processRows = new();
    readonly ObservableCollection<ProcessRowVm> _processView = new();
    ProcessSort _processSort = ProcessSort.Cpu;
    bool _processBusy;

    void UpdateProcessTimer()
    {
        var on = Tabs.SelectedItem == ProcessesTab;
        if (on && _processTimer is null)
        {
            _processTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _processTimer.Tick += async (_, _) => { if (IsVisible) await RefreshProcessesAsync(); };
            _processTimer.Start();
            _ = RefreshProcessesAsync();
        }
        else if (!on && _processTimer is not null)
        {
            _processTimer.Stop();
            _processTimer = null;
        }
    }

    async Task RefreshProcessesAsync()
    {
        if (_processBusy) return;
        _processBusy = true;
        try
        {
            _processRows = await ProcessManager.SnapshotAsync(TimeSpan.FromSeconds(1));
            // a meio de um clique a linha não pode passar a ser outro processo (ex.: "Terminar"); mostra na próxima volta
            if (Mouse.LeftButton != MouseButtonState.Pressed) ShowProcesses();
        }
        catch (Exception ex)
        {
            App.Log(ex);
            ProcessSummary.Text = Ui.Error(ex, Loc.T("Não deu para ler os processos: "));
        }
        finally { _processBusy = false; }
    }

    void ShowProcesses()
    {
        var shown = ProcessManager.Query(_processRows, ProcessFilter.Text, _processSort);
        ProcessRowVm.Sync(_processView, shown.Take(200).ToList());
        ProcessList.ItemsSource ??= _processView;
        ProcessSummary.Text = _processRows.Count == 0
            ? Loc.T("A ler os processos…")
            : Loc.T($"{_processRows.Count} processos · a mostrar {Math.Min(200, shown.Count)}");
        ProcessEmpty.Visibility = shown.Count == 0 && _processRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ProcessFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ProcessFilterPlaceholder != null) ProcessFilterPlaceholder.Visibility = ProcessFilter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (ProcessList != null) ShowProcesses();
    }

    void ProcessSort_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string t } || ProcessList is null) return;
        _processSort = Enum.Parse<ProcessSort>(t);
        ShowProcesses();
    }

    void ProcessOpen_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ProcessRowVm { Row.Path: { } path }) ProcessManager.OpenLocation(path);
    }

    async void ProcessEnd_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ProcessRowVm vm) return;
        var row = vm.Row;
        if (MessageBox.Show(this, Loc.T($"Terminar {row.Name} (PID {row.Pid})?\n\nO trabalho não guardado nessa app perde-se. Fica registado no Histórico, mas não dá para desfazer."),
                Loc.T("Terminar processo"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            var msg = await Task.Run(() => ProcessManager.End(row));
            _processRows.RemoveAll(r => r.Pid == row.Pid);
            ShowProcesses();
            ProcessSummary.Text = msg;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, Ui.Error(ex, ""), "Rigwise", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
