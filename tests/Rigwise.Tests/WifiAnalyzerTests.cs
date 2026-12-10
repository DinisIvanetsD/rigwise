using Rigwise.Core;
using Rigwise.Core.Network;
using Xunit;

namespace Rigwise.Tests;

[Collection("loc")]
public class WifiAnalyzerTests
{
    const string IfaceEn = """
        There is 1 interface on the system:

            Name                   : Wi-Fi
            State                  : connected
            SSID                   : Casa
            AP BSSID               : aa:bb:cc:00:00:01
            Band                   : 2.4 GHz
            Radio type             : 802.11n
            Authentication         : WPA2-Personal
            Channel                : 3
            Receive rate (Mbps)    : 144.4
            Transmit rate (Mbps)   : 72
            Signal                 : 42%
        """;

    const string NetsEn = """
        SSID 1 : Casa
            Network type            : Infrastructure
            Authentication          : WPA2-Personal
            BSSID 1                 : aa:bb:cc:00:00:01
                 Signal             : 42%
                 Radio type         : 802.11n
                 Band               : 2.4 GHz
                 Channel            : 3
            BSSID 2                 : aa:bb:cc:00:00:02
                 Signal             : 30%
                 Band               : 5 GHz
                 Channel            : 36
        SSID 2 : Vizinho1
            Authentication          : WPA2-Personal
            BSSID 1                 : 11:00:00:00:00:01
                 Signal             : 90%
                 Channel            : 1
        SSID 3 : Vizinho2
            Authentication          : WPA3-Personal
            BSSID 1                 : 11:00:00:00:00:02
                 Signal             : 80%
                 Channel            : 4
        SSID 4 : Vizinho3
            BSSID 1                 : 11:00:00:00:00:03
                 Sinal              : 70%
                 Canal              : 2
        """;

    [Fact]
    public void Parses_connection_and_networks()
    {
        var r = WifiAnalyzer.Build(IfaceEn, NetsEn);
        Assert.Equal(WifiScanState.Ok, r.State);
        Assert.Equal("Casa", r.Current!.Ssid);
        Assert.Equal(42, r.Current.SignalPercent);
        Assert.Equal(2.4, r.Current.BandGHz);
        Assert.Equal(144.4, r.Current.ReceiveMbps);
        Assert.Equal(5, r.Nearby.Count);
        Assert.Equal(5, r.Nearby.Single(a => a.Channel == 36).BandGHz);
        Assert.Equal(2.4, r.Nearby.Single(a => a.Channel == 2).BandGHz); // banda deduzida do canal
    }

    [Fact]
    public void Advises_weak_signal_5ghz_and_crowded_channel()
    {
        var r = WifiAnalyzer.Build(IfaceEn, NetsEn);
        Assert.Equal(11, r.BestChannel24);
        Assert.Contains(r.Advice, f => f.Title.Contains("42%"));
        Assert.Contains(r.Advice, f => f.Title.Contains("5 GHz"));
        Assert.Contains(r.Advice, f => f.Title.Contains("canal 3"));
        Assert.All(r.Advice, f => Assert.Empty(f.Actions)); // só conselhos: nunca mexe no router
    }

    [Fact]
    public void Portuguese_netsh_output()
    {
        const string pt = """
                Nome                   : Wi-Fi
                Estado                 : ligado
                SSID                   : Rede
                Canal                  : 44
                Sinal                  : 99%
                Autenticação           : Aberta
            """;
        var c = WifiAnalyzer.ParseInterface(pt)!;
        Assert.Equal(44, c.Channel);
        Assert.Equal(5, c.BandGHz);
        var r = WifiAnalyzer.Build(pt, "");
        Assert.Contains(r.Advice, f => f.Severity == Severity.Critical); // rede aberta
    }

    [Theory]
    [InlineData("    State : disconnected\n    SSID : x", WifiScanState.Unknown)]
    [InlineData("There is no wireless interface on the system.", WifiScanState.NoAdapter)]
    [InlineData("The Wireless AutoConfig Service (wlansvc) is not running.", WifiScanState.ServiceStopped)]
    [InlineData("    Radio status : Hardware On\n                   Software Off", WifiScanState.Off)]
    public void Not_connected_states(string iface, WifiScanState state)
    {
        var r = WifiAnalyzer.Build(iface, "");
        Assert.Null(r.Current);
        Assert.Equal(state, r.State);
        Assert.Empty(r.Nearby);
    }

    [Fact]
    public void Location_permission_blocks_only_the_scan()
    {
        var r = WifiAnalyzer.Build(IfaceEn, "Network shell commands need location permission to access WLAN information.");
        Assert.Equal(WifiScanState.NeedsLocation, r.State);
        Assert.NotNull(r.Current);
        Assert.Empty(r.Nearby);
        Assert.Null(r.BestChannel24);
    }

    [Fact]
    public void Garbage_is_harmless()
    {
        var r = WifiAnalyzer.Build("::::\n\0\nSignal : 900%\nChannel : abc", "BSSID 1 : x\n Signal : -5%");
        Assert.Null(r.Current);
        Assert.Single(r.Nearby);
        Assert.Null(r.Nearby[0].SignalPercent);
        Assert.Null(r.Nearby[0].Channel);
    }

    [Fact]
    public void Channels_count_overlap_on_24ghz()
    {
        var ch = WifiAnalyzer.Channels(WifiAnalyzer.ParseNetworks(NetsEn));
        Assert.Equal(4, ch.Single(c => c.Channel == 3).Overlapping); // 1, 2, 3, 4
        Assert.Equal(1, ch.Single(c => c.Channel == 36).Overlapping);
    }
}
