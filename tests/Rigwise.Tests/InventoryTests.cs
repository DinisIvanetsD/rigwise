using Rigwise.Core.Reports;
using Rigwise.Core.Util;
using Xunit;

namespace Rigwise.Tests;

[Collection("loc")]
public class InventoryTests
{
    static PcInventory Sample() => new()
    {
        Id = "ABCDEF123456", Label = "PC da sala", Generated = new DateTime(2026, 12, 9, 10, 0, 0), AppVersion = "1.0.0",
        Os = "Windows 11 Pro 24H2", Cpu = "AMD Ryzen 7 7800X3D", Gpu = "RTX 4070", RamGb = 32, DiskTotalGb = 2000, DiskFreeGb = 800,
        SecurityScore = 86, Health = 90, Apps = 120,
        Sections = new() { new("Sistema", new() { new("Modelo", "ASUS ROG") }) },
    };

    [Theory]
    [InlineData(@"C:\Users\joana\AppData", @"C:\Users\<utilizador>\AppData")]
    [InlineData("Ligado a DESKTOP-JOANA", "Ligado a <pc>")]
    [InlineData("MAC 28:ee:52:08:19:a5 e 28-EE-52-08-19-A5", "MAC <mac> e <mac>")]
    [InlineData("conta joana.silva@gmail.com", "conta <email>")]
    [InlineData("Chave VK7JG-NPHTM-C97JM-9MPGT-3V66T", "Chave <chave>")]
    [InlineData("Versão 10.0.26100.1", "Versão 10.0.26100.1")] // versões não são MAC
    [InlineData("", "")]
    public void Sensitive_data_is_hidden(string input, string expected) =>
        Assert.Equal(expected, PcSummary.RedactSensitive(input, "joana", "DESKTOP-JOANA"));

    [Fact]
    public void Redact_covers_every_text_of_the_inventory()
    {
        var inv = Sample();
        inv.Label = "PC do joana";
        inv.Sections = new() { new("Rede", new() { new("Ethernet", "28:ee:52:08:19:a5 · DESKTOP-JOANA") }) };
        Inventory.Redact(inv, "joana", "DESKTOP-JOANA");
        var json = Inventory.ToJson(inv);
        Assert.DoesNotContain("joana", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("28:ee", json);
    }

    [Fact]
    public void Json_round_trips()
    {
        var back = Inventory.Parse(Inventory.ToJson(Sample()))!;
        Assert.Equal("PC da sala", back.Label);
        Assert.Equal(32, back.RamGb);
        Assert.Equal(86, back.SecurityScore);
        Assert.Equal("ASUS ROG", back.Sections[0].Rows[0].Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("lixo")]
    [InlineData("[]")]
    [InlineData("""{"Schema":99,"Id":"x","Generated":"2026-01-01T00:00:00"}""")] // versão desconhecida
    [InlineData("""{"Schema":1,"Id":"","Generated":"2026-01-01T00:00:00"}""")]  // sem ID
    [InlineData("""{"Schema":1,"Id":"x"}""")]                                    // sem data
    public void Garbage_or_foreign_files_are_refused(string json) => Assert.Null(Inventory.Parse(json));

    [Fact]
    public void Impossible_values_become_unknown_and_long_text_is_clipped()
    {
        var inv = Sample();
        inv.RamGb = -4; inv.SecurityScore = 900; inv.Health = -1; inv.DiskFreeGb = 5000; inv.Apps = -3;
        inv.Label = new string('x', 500);
        var back = Inventory.Parse(Inventory.ToJson(inv))!;
        Assert.Null(back.RamGb);
        Assert.Null(back.SecurityScore);
        Assert.Null(back.Health);
        Assert.Null(back.DiskFreeGb); // mais livre do que o total
        Assert.Equal(0, back.Apps);
        Assert.True(back.Label.Length <= 61);
    }

    [Fact]
    public void Too_big_file_is_refused() =>
        Assert.Null(Inventory.Parse(new string(' ', (int)Inventory.MaxImportBytes + 1)));

    [Fact]
    public void Html_escapes_everything()
    {
        var inv = Sample();
        inv.Label = "<script>alert(1)</script>";
        inv.Sections = new() { new("<b>", new() { new("x", "<img src=x onerror=alert(1)>") }) };
        var html = Inventory.ToHtml(inv);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<img", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    [Fact]
    public void Machine_id_is_stable_and_anonymous()
    {
        var id = Inventory.MachineId();
        Assert.Equal(id, Inventory.MachineId());
        Assert.Equal(12, id.Length);
        Assert.DoesNotContain(Environment.MachineName, id, StringComparison.OrdinalIgnoreCase);
    }
}
