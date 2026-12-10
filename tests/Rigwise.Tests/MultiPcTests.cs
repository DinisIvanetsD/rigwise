using Rigwise.Core.Reports;
using Xunit;

namespace Rigwise.Tests;

[CollectionDefinition("pcs", DisableParallelization = true)]
public class PcsCollection { }

[Collection("pcs")] // usa RIGWISE_PCS_DIR
public class MultiPcTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"pcs-{Guid.NewGuid():N}");
    readonly string _in = Path.Combine(Path.GetTempPath(), $"pcs-in-{Guid.NewGuid():N}");
    public MultiPcTests() { Environment.SetEnvironmentVariable("RIGWISE_PCS_DIR", _dir); Directory.CreateDirectory(_in); }
    public void Dispose()
    {
        Environment.SetEnvironmentVariable("RIGWISE_PCS_DIR", null);
        foreach (var d in new[] { _dir, _in }) if (Directory.Exists(d)) Directory.Delete(d, true);
    }

    static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0);
    static PcInventory Pc(string id, DateTime when, string label = "PC") =>
        new() { Id = id, Label = label, Generated = when, AppVersion = "1.0", RamGb = 16, DiskTotalGb = 1000, DiskFreeGb = 500, SecurityScore = 90, Health = 90 };

    string File_(PcInventory inv, string name = "a.json")
    {
        var p = Path.Combine(_in, name);
        File.WriteAllText(p, Inventory.ToJson(inv));
        return p;
    }

    [Fact]
    public void Import_adds_then_only_newer_replaces()
    {
        Assert.Equal(ImportOutcome.Added, MultiPc.Import(File_(Pc("AAAA1111", Now.AddDays(-2), "Sala"))).Outcome);
        Assert.Equal(ImportOutcome.Older, MultiPc.Import(File_(Pc("AAAA1111", Now.AddDays(-5), "Velho"), "b.json")).Outcome);
        Assert.Equal(ImportOutcome.Updated, MultiPc.Import(File_(Pc("AAAA1111", Now, "Sala nova"), "c.json")).Outcome);
        var all = MultiPc.LoadAll();
        Assert.Single(all);
        Assert.Equal("Sala nova", all[0].Label);
    }

    [Fact]
    public void Garbage_missing_and_huge_files_are_refused()
    {
        var junk = Path.Combine(_in, "junk.json");
        File.WriteAllText(junk, "{ nada disto é um inventário");
        Assert.Equal(ImportOutcome.Invalid, MultiPc.Import(junk).Outcome);
        Assert.Equal(ImportOutcome.Invalid, MultiPc.Import(Path.Combine(_in, "nao-existe.json")).Outcome);
        var big = Path.Combine(_in, "big.json");
        using (var f = File.Create(big)) f.SetLength(Inventory.MaxImportBytes + 1);
        Assert.Equal(ImportOutcome.TooBig, MultiPc.Import(big).Outcome);
        Assert.Empty(MultiPc.LoadAll());
    }

    [Theory]
    [InlineData(@"..\..\evil")]
    [InlineData("a/b")]
    [InlineData("x")]
    [InlineData("")]
    public void Ids_that_could_be_paths_are_refused(string id)
    {
        Assert.Equal(ImportOutcome.Invalid, MultiPc.Add(Pc(id, Now)).Outcome);
        Assert.False(MultiPc.Remove(id));
    }

    [Fact]
    public void Remove_deletes_only_the_saved_copy()
    {
        var src = File_(Pc("BBBB2222", Now));
        MultiPc.Import(src);
        Assert.True(MultiPc.Remove("BBBB2222"));
        Assert.True(File.Exists(src));
        Assert.Empty(MultiPc.LoadAll());
    }

    [Fact]
    public void Compare_flags_what_needs_attention_first()
    {
        var bad = Pc("CCCC0001", Now.AddDays(-40), "Escritório");
        bad.SecurityScore = 50; bad.DiskFreeGb = 50; bad.RamGb = 4;
        var list = MultiPc.Compare(new[] { Pc("CCCC0002", Now, "Casa"), bad }, Now);
        Assert.Equal("Escritório", list[0].Inv.Label);
        Assert.Equal(4, list[0].Flags.Count);
        Assert.Empty(list[1].Flags);
    }

    [Fact]
    public void Unknown_values_raise_no_flags() =>
        Assert.Empty(MultiPc.Compare(new[] { new PcInventory { Id = "DDDD0001", Generated = Now } }, Now)[0].Flags);
}
