using System.Text.RegularExpressions;
using Rigwise.Core.Util;

namespace Rigwise.Core.Network;

/// <summary>Um ponto de acesso visto pela placa (um SSID pode ter vários: 2,4 e 5 GHz, repetidores…).</summary>
public sealed record WifiAccessPoint(string Ssid, string Bssid, int? SignalPercent, int? Channel, double? BandGHz, string? Radio, string? Auth);

/// <summary>A ligação atual. Null nos campos que o Windows não deu.</summary>
public sealed record WifiConnection(string? Ssid, string? Bssid, int? SignalPercent, int? Channel, double? BandGHz, string? Radio,
    string? Auth, double? ReceiveMbps, double? TransmitMbps);

public enum WifiScanState { Ok, NoAdapter, Off, NeedsLocation, ServiceStopped, Unknown }

public sealed record WifiChannelLoad(int Channel, double BandGHz, int Networks, int Overlapping);

public sealed record WifiReport(WifiScanState State, WifiConnection? Current, IReadOnlyList<WifiAccessPoint> Nearby,
    IReadOnlyList<WifiChannelLoad> Channels, int? BestChannel24, IReadOnlyList<Finding> Advice);

/// <summary>
/// Analisador de Wi-Fi: ligação atual, redes à volta, ocupação dos canais e conselhos. Só lê (netsh wlan).
/// Complementa <see cref="NetworkDiagnostics"/> (que já mede sinal/canal) e reusa <see cref="PingTester"/> para o router.
/// </summary>
public static class WifiAnalyzer
{
    public static async Task<WifiReport> ReadAsync(CancellationToken ct = default)
    {
        var iface = await Shell.RunAsync("netsh", "wlan show interfaces", 15_000, ct: ct);
        var nets = await Shell.RunAsync("netsh", "wlan show networks mode=bssid", 20_000, ct: ct);
        return Build(iface.StdOut + "\n" + iface.StdErr, nets.StdOut + "\n" + nets.StdErr);
    }

    /// <summary>Latência e perdas até ao router (reusa o PingTester). null sem ligação ativa.</summary>
    public static async Task<PingStats?> PingRouterAsync(CancellationToken ct = default)
    {
        var c = NetworkDiagnostics.GetActiveConnection();
        if (c is null) return null;
        var gw = c.Gateway.ToString();
        return await PingTester.PingAsync(Loc.T("Router"), gw, 30, 100, tcpFallback: false, ct: ct);
    }

    static readonly Regex KeyValue = new(@"^\s*(?<k>[^:]+?)\s*:\s*(?<v>.*?)\s*$");

    static bool Key(string k, params string[] names) => names.Any(n => k.Equals(n, StringComparison.OrdinalIgnoreCase));

    /// <summary>Puro: recebe o texto do netsh (inglês ou português) e devolve o relatório.</summary>
    public static WifiReport Build(string interfaces, string networks)
    {
        var state = StateOf(interfaces + "\n" + networks);
        var current = ParseInterface(interfaces);
        var nearby = state is WifiScanState.NeedsLocation or WifiScanState.ServiceStopped or WifiScanState.NoAdapter
            ? new List<WifiAccessPoint>() : ParseNetworks(networks);
        if (state == WifiScanState.Unknown && (current != null || nearby.Count > 0)) state = WifiScanState.Ok;
        var channels = Channels(nearby);
        var best = BestChannel24(nearby);
        return new WifiReport(state, current, nearby, channels, best, Advise(state, current, nearby, best));
    }

    static WifiScanState StateOf(string text)
    {
        if (Regex.IsMatch(text, @"location|localiza", RegexOptions.IgnoreCase)) return WifiScanState.NeedsLocation;
        if (Regex.IsMatch(text, @"wlansvc", RegexOptions.IgnoreCase)) return WifiScanState.ServiceStopped;
        if (Regex.IsMatch(text, @"no wireless interface|não existe nenhuma interface sem fios|There is no wireless", RegexOptions.IgnoreCase)) return WifiScanState.NoAdapter;
        if (Regex.IsMatch(text, @"Software Off|Software Desligado|Software Desativado", RegexOptions.IgnoreCase)) return WifiScanState.Off;
        return WifiScanState.Unknown;
    }

    public static WifiConnection? ParseInterface(string text)
    {
        string? ssid = null, bssid = null, radio = null, auth = null, state = null;
        int? signal = null, channel = null;
        double? band = null, rx = null, tx = null;
        foreach (var line in text.Split('\n'))
        {
            var m = KeyValue.Match(line);
            if (!m.Success) continue;
            var k = m.Groups["k"].Value; var v = m.Groups["v"].Value;
            if (Key(k, "SSID")) ssid = v;
            else if (Key(k, "BSSID", "AP BSSID")) bssid = v;
            else if (Key(k, "State", "Estado")) state = v;
            else if (Key(k, "Signal", "Sinal")) signal = Percent(v);
            else if (Key(k, "Channel", "Canal")) channel = Int(v);
            else if (Key(k, "Band", "Banda")) band = Band(v);
            else if (Key(k, "Radio type", "Tipo de rádio", "Tipo de radio")) radio = v;
            else if (Key(k, "Authentication", "Autenticação", "Autenticacao")) auth = v;
            else if (k.StartsWith("Receive rate", StringComparison.OrdinalIgnoreCase) || k.StartsWith("Velocidade de rece", StringComparison.OrdinalIgnoreCase)) rx = Num(v);
            else if (k.StartsWith("Transmit rate", StringComparison.OrdinalIgnoreCase) || k.StartsWith("Velocidade de trans", StringComparison.OrdinalIgnoreCase)) tx = Num(v);
        }
        if (string.IsNullOrEmpty(ssid) || state is { } st && Regex.IsMatch(st, "disconnected|desligad", RegexOptions.IgnoreCase)) return null;
        band ??= BandOf(channel);
        return new WifiConnection(ssid, bssid, signal, channel, band, radio, auth, rx, tx);
    }

    public static List<WifiAccessPoint> ParseNetworks(string text)
    {
        var list = new List<WifiAccessPoint>();
        string ssid = ""; string? auth = null;
        string? bssid = null, radio = null; int? signal = null, channel = null; double? band = null;
        void Flush()
        {
            if (bssid != null) list.Add(new WifiAccessPoint(ssid, bssid, signal, channel, band ?? BandOf(channel), radio, auth));
            bssid = null; radio = null; signal = null; channel = null; band = null;
        }
        foreach (var line in text.Split('\n'))
        {
            var m = KeyValue.Match(line);
            if (!m.Success) continue;
            var k = m.Groups["k"].Value; var v = m.Groups["v"].Value;
            if (Regex.IsMatch(k, @"^SSID\s+\d+$", RegexOptions.IgnoreCase)) { Flush(); ssid = v; auth = null; }
            else if (Regex.IsMatch(k, @"^BSSID\s+\d+$", RegexOptions.IgnoreCase)) { Flush(); bssid = v; }
            else if (Key(k, "Authentication", "Autenticação", "Autenticacao")) auth = v;
            else if (Key(k, "Signal", "Sinal")) signal = Percent(v);
            else if (Key(k, "Channel", "Canal")) channel = Int(v);
            else if (Key(k, "Band", "Banda")) band = Band(v);
            else if (Key(k, "Radio type", "Tipo de rádio", "Tipo de radio")) radio = v;
        }
        Flush();
        return list;
    }

    /// <summary>Redes por canal. No 2,4 GHz os canais a menos de 5 de distância sobrepõem-se (1, 6 e 11 não).</summary>
    public static List<WifiChannelLoad> Channels(IReadOnlyList<WifiAccessPoint> aps) =>
        aps.Where(a => a.Channel is > 0)
           .GroupBy(a => a.Channel!.Value)
           .Select(g =>
           {
               var band = g.First().BandGHz ?? BandOf(g.Key) ?? 0;
               var overlap = band < 3 ? aps.Count(a => a.Channel is int c && c <= 14 && Math.Abs(c - g.Key) < 5) : g.Count();
               return new WifiChannelLoad(g.Key, band, g.Count(), overlap);
           })
           .OrderBy(c => c.BandGHz).ThenBy(c => c.Channel).ToList();

    /// <summary>O menos ocupado entre 1, 6 e 11 (pesa o sinal: uma rede forte por perto incomoda mais). null sem redes 2,4 GHz.</summary>
    public static int? BestChannel24(IReadOnlyList<WifiAccessPoint> aps)
    {
        var two = aps.Where(a => a.Channel is >= 1 and <= 14).ToList();
        if (two.Count == 0) return null;
        return new[] { 1, 6, 11 }.MinBy(ch => two.Where(a => Math.Abs(a.Channel!.Value - ch) < 5).Sum(a => 1 + (a.SignalPercent ?? 50) / 100.0));
    }

    public static List<Finding> Advise(WifiScanState state, WifiConnection? cur, IReadOnlyList<WifiAccessPoint> aps, int? best24)
    {
        const string cat = "Wi-Fi";
        var list = new List<Finding>();
        if (state == WifiScanState.NeedsLocation)
            list.Add(new Finding { Category = cat, Severity = Severity.Info, Title = Loc.T("O Windows precisa da Localização para mostrar as redes à volta"),
                Description = Loc.T("Liga Definições › Privacidade › Localização (e \"Permitir que as aplicações de ambiente de trabalho acedam\"). A ligação atual continua a ser lida.") });
        if (state == WifiScanState.ServiceStopped)
            list.Add(new Finding { Category = cat, Severity = Severity.Info, Title = Loc.T("O serviço de Wi-Fi do Windows não está a correr"),
                Description = Loc.T("Normal se este PC só usa cabo.") });
        if (cur is null) return list;
        if (cur.SignalPercent is int s && s < 50)
            list.Add(new Finding { Category = cat, Severity = s < 30 ? Severity.Critical : Severity.Warning, Title = Loc.T($"Sinal fraco ({s}%)"),
                Description = Loc.T("Aproxima o PC do router, tira obstáculos (paredes, metal) ou usa cabo para jogar.") });
        if (cur.BandGHz is < 3)
        {
            var five = aps.Any(a => a.Ssid == cur.Ssid && a.BandGHz is > 4);
            if (five)
                list.Add(new Finding { Category = cat, Severity = Severity.Warning, Title = Loc.T("Estás no 2,4 GHz mas o router também tem 5 GHz"),
                    Description = Loc.T("O 5 GHz costuma ser mais rápido e com menos interferência perto do router. Escolhe-o nas redes Wi-Fi do Windows.") });
            if (best24 is int b && cur.Channel is int ch && ch != b)
            {
                var here = aps.Count(a => a.Channel is int c && c <= 14 && Math.Abs(c - ch) < 5 && a.Bssid != cur.Bssid);
                if (here >= 3)
                    list.Add(new Finding { Category = cat, Severity = Severity.Info, Title = Loc.T($"O canal {ch} está cheio ({here} redes por perto)"),
                        Description = Loc.T($"O canal {b} está mais livre. Muda-o na página de configuração do router (a app não mexe no router).") });
            }
        }
        if (cur.Auth is { } auth && Regex.IsMatch(auth, @"^\s*(Open|Aberta|Abrir)\s*$|WEP", RegexOptions.IgnoreCase))
            list.Add(new Finding { Category = cat, Severity = Severity.Critical, Title = Loc.T("A rede Wi-Fi não está protegida"),
                Description = Loc.T("Qualquer pessoa por perto pode ver o tráfego que não for cifrado. Usa WPA2 ou WPA3 no router.") });
        return list;
    }

    static int? Percent(string v) => Regex.Match(v, @"(?<![-\d])(\d+)\s*%") is { Success: true } m && int.Parse(m.Groups[1].Value) is var p && p <= 100 ? p : null;
    static int? Int(string v) => Regex.Match(v, @"^\d+") is { Success: true } m && int.TryParse(m.Value, out var n) ? n : null;
    static double? Num(string v) => double.TryParse(Regex.Match(v, @"[\d.,]+").Value.Replace(',', '.'), System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
    static double? Band(string v) => v.Contains("2.4") || v.Contains("2,4") ? 2.4 : v.Contains('6') && !v.Contains('5') ? 6 : v.Contains('5') ? 5 : null;
    static double? BandOf(int? ch) => ch switch { >= 1 and <= 14 => 2.4, > 14 => 5, _ => null };
}
