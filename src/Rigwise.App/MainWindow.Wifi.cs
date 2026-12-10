using System.Windows;
using Rigwise.Core.Network;
using Rigwise.Core.Util;

namespace Rigwise.App;

public sealed record WifiApVm(WifiAccessPoint A, bool Mine)
{
    public string Ssid => string.IsNullOrWhiteSpace(A.Ssid) ? Loc.T("(rede escondida)") : A.Ssid;
    public string Detail => string.Join(" · ", new[]
    {
        A.BandGHz is double b ? $"{b:0.#} GHz" : null, A.Channel is int c ? Loc.T($"canal {c}") : null, A.Radio, A.Auth,
        Mine ? Loc.T("a tua ligação") : null,
    }.Where(x => !string.IsNullOrEmpty(x)));
    public double Bar => A.SignalPercent ?? 0;
    public string Signal => A.SignalPercent is int s ? $"{s}%" : "—";
}

/// <summary>Analisador de Wi-Fi (só lê).</summary>
public partial class MainWindow
{
    bool _wifiBusy, _wifiLoaded;
    CancellationTokenSource? _wifiPingCts;

    async Task LoadWifiAsync()
    {
        if (_wifiBusy) return;
        _wifiBusy = _wifiLoaded = true;
        WifiRefreshButton.IsEnabled = false;
        WifiSummary.Text = Loc.T("A ler o Wi-Fi…");
        try
        {
            var r = await WifiAnalyzer.ReadAsync();
            var c = r.Current;
            WifiSummary.Text = c is null
                ? r.State switch
                {
                    WifiScanState.NoAdapter => Loc.T("Este PC não tem placa Wi-Fi."),
                    WifiScanState.Off => Loc.T("O Wi-Fi está desligado."),
                    WifiScanState.ServiceStopped => Loc.T("O serviço de Wi-Fi não está a correr."),
                    _ => Loc.T("Não estás ligado por Wi-Fi."),
                }
                : Loc.T($"{c.Ssid} · sinal {(c.SignalPercent is int s ? s + "%" : "—")}");
            WifiDetail.Text = c is null ? r.State switch
                {
                    WifiScanState.Off => Loc.T("Liga-o em Definições de Wi-Fi (ou na tecla de Wi-Fi do portátil)."),
                    WifiScanState.ServiceStopped => Loc.T("O serviço \"Configuração Automática de WLAN\" (WlanSvc) está parado."),
                    _ => "",
                } : string.Join(" · ", new[]
            {
                c.BandGHz is double b ? $"{b:0.#} GHz" : null, c.Channel is int ch ? Loc.T($"canal {ch}") : null, c.Radio, c.Auth,
                c.ReceiveMbps is double rx ? Loc.T($"{rx:N0} Mbps a receber") : null,
            }.Where(x => !string.IsNullOrEmpty(x)));
            WifiAdvice.ItemsSource = r.Advice.Select(f => new AdviceVm(f.Title, f.Description, f.Severity)).ToList();
            WifiLocationButton.Visibility = r.State == WifiScanState.NeedsLocation ? Visibility.Visible : Visibility.Collapsed;
            WifiNearby.ItemsSource = r.Nearby.OrderByDescending(a => a.SignalPercent ?? -1)
                .Select(a => new WifiApVm(a, c?.Bssid is { } me && a.Bssid.Equals(me, StringComparison.OrdinalIgnoreCase))).ToList();
            WifiChannels.Text = r.Channels.Count == 0 ? Loc.T("Sem redes à volta para comparar.")
                : Loc.T("Redes por canal: ") + string.Join(" · ", r.Channels.Select(x => $"{x.Channel} ({x.Networks})"))
                  + (r.BestChannel24 is int best ? Loc.T($" — o mais livre no 2,4 GHz é o {best}.") : "");
        }
        catch (Exception ex)
        {
            App.Log(ex);
            WifiSummary.Text = Ui.Error(ex, Loc.T("Não deu para ler o Wi-Fi: "));
        }
        finally
        {
            _wifiBusy = false;
            WifiRefreshButton.IsEnabled = true;
        }
    }

    async void WifiRefresh_Click(object sender, RoutedEventArgs e) => await LoadWifiAsync();
    void WifiSettings_Click(object sender, RoutedEventArgs e) => Shell.Open("ms-settings:network-wifi");
    void WifiLocation_Click(object sender, RoutedEventArgs e) => Shell.Open("ms-settings:privacy-location");

    async void WifiPing_Click(object sender, RoutedEventArgs e)
    {
        if (_wifiPingCts != null) { _wifiPingCts.Cancel(); return; }
        _wifiPingCts = new CancellationTokenSource();
        WifiPingButton.Content = Loc.T("Cancelar");
        WifiPingResult.Text = Loc.T("A medir a ligação ao router (3 segundos)…");
        try
        {
            var p = await WifiAnalyzer.PingRouterAsync(_wifiPingCts.Token);
            WifiPingResult.Text = p is null ? Loc.T("Sem ligação a um router.")
                : !p.Reachable ? Loc.T("O router não respondeu.")
                : Loc.T($"Router: {p.Avg:N0} ms em média · variação {p.Jitter:N0} ms · {p.LossPercent:N0}% perdidos. Numa rede boa: 1–5 ms e 0%.");
        }
        catch (OperationCanceledException) { WifiPingResult.Text = Loc.T("Cancelado."); }
        catch (Exception ex) { WifiPingResult.Text = Ui.Error(ex, ""); }
        finally
        {
            _wifiPingCts = null;
            WifiPingButton.Content = Loc.T("Testar o router");
        }
    }
}
