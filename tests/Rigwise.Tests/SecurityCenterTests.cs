using System.Text.Json;
using Rigwise.Core.Security;
using Xunit;

namespace Rigwise.Tests;

[Collection("loc")]
public class SecurityCenterTests
{
    static Dictionary<string, JsonElement> Probe(string json) =>
        JsonDocument.Parse(json).RootElement.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone());

    static SecurityItem Item(string json, object? lua, string key) =>
        SecurityCenter.Build(Probe(json), lua).First(i => i.Key == key);

    [Fact]
    public void Defender_realtime_off_is_at_risk_not_unknown()
    {
        var it = Item("""{"defender":{"AntivirusEnabled":true,"RealTimeProtectionEnabled":false}}""", 1, "defender");
        Assert.Equal(ProtectionState.AtRisk, it.State);
        Assert.NotNull(it.Advice);
    }

    [Fact]
    public void Defender_all_on_is_protected()
    {
        var it = Item("""{"defender":{"AntivirusEnabled":true,"RealTimeProtectionEnabled":true}}""", 1, "defender");
        Assert.Equal(ProtectionState.Protected, it.State);
    }

    [Fact]
    public void Missing_value_is_unknown_never_protected()
    {
        var it = Item("""{"defender":null}""", 1, "defender");
        Assert.Equal(ProtectionState.Unknown, it.State);
    }

    [Fact]
    public void Firewall_reports_the_off_profiles()
    {
        var it = Item("""{"firewall":[{"Name":"Domain","Enabled":true},{"Name":"Public","Enabled":false}]}""", 1, "firewall");
        Assert.Equal(ProtectionState.AtRisk, it.State);
        Assert.Contains("Public", it.Detail);
    }

    [Fact]
    public void Firewall_enabled_as_enum_number_is_protected()
    {
        // é assim que o ConvertTo-Json devolve o GpoBoolean num PC real
        Assert.Equal(ProtectionState.Protected, Item("""{"firewall":[{"Name":"Domain","Enabled":1},{"Name":"Private","Enabled":1},{"Name":"Public","Enabled":1}]}""", 1, "firewall").State);
        var off = Item("""{"firewall":[{"Name":"Domain","Enabled":1},{"Name":"Public","Enabled":0}]}""", 1, "firewall");
        Assert.Equal(ProtectionState.AtRisk, off.State);
        Assert.Contains("Public", off.Detail);
    }

    [Fact]
    public void Secure_boot_on_bios_is_not_supported_not_at_risk()
    {
        var it = Item("""{"secureboot":"unsupported"}""", 1, "secureboot");
        Assert.Equal(ProtectionState.NotSupported, it.State);
    }

    [Fact]
    public void Tpm_absent_is_not_supported()
    {
        var it = Item("""{"tpm":{"TpmPresent":false,"TpmReady":false}}""", 1, "tpm");
        Assert.Equal(ProtectionState.NotSupported, it.State);
    }

    [Fact]
    public void Tpm_unreadable_without_admin_is_not_called_absent()
    {
        // o Get-Tpm sem administrador devolve nulls: não é "sem TPM"
        Assert.Equal(ProtectionState.Unknown, Item("""{"tpm":{"TpmPresent":null,"TpmReady":null}}""", 1, "tpm").State);
        Assert.Equal(ProtectionState.Protected, Item("""{"tpm":{"TpmPresent":true,"TpmReady":null}}""", 1, "tpm").State);
    }

    [Fact]
    public void Uac_zero_is_at_risk()
    {
        Assert.Equal(ProtectionState.AtRisk, Item("""{"defender":null}""", 0, "uac").State);
        Assert.Equal(ProtectionState.Protected, Item("""{"defender":null}""", 1, "uac").State);
        Assert.Equal(ProtectionState.Unknown, Item("""{"defender":null}""", null, "uac").State);
    }

    [Fact]
    public void Score_ignores_not_supported_and_unknown()
    {
        // 1 protegido (uac), 1 em risco (defender), secureboot não suportado (fora da conta) → 50
        var items = SecurityCenter.Build(
            Probe("""{"defender":{"AntivirusEnabled":true,"RealTimeProtectionEnabled":false},"secureboot":"unsupported"}"""), 1);
        Assert.Equal(ProtectionState.NotSupported, items.First(i => i.Key == "secureboot").State);
        // defender AtRisk + uac Protected entre os aplicáveis; os restantes vêm Unknown (fora da conta)
        var score = SecurityCenter.ScoreOf(items);
        Assert.Equal(50, score);
    }

    [Fact]
    public void Restore_points_parse_newest_first()
    {
        var pts = RestorePoints.Parse("""
            [{"SequenceNumber":1,"Description":"a","CreationTime":"20261201100000.000000-000"},
             {"SequenceNumber":2,"Description":"b","CreationTime":"20261209100000.000000-000"}]
            """);
        Assert.Equal(2, pts.Count);
        Assert.Equal("b", pts[0].Description);          // mais recente primeiro
        Assert.Equal(new DateTime(2026, 12, 9, 10, 0, 0), pts[0].When);
    }

    [Fact]
    public void Restore_points_handle_a_single_object_and_junk()
    {
        Assert.Single(RestorePoints.Parse("""{"SequenceNumber":5,"Description":"só um","CreationTime":"20260101000000.000000-000"}"""));
        Assert.Empty(RestorePoints.Parse("lixo"));
        Assert.Empty(RestorePoints.Parse(""));
    }
}
