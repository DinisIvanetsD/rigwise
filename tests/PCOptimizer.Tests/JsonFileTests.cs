using PCOptimizer.Core.Util;
using Xunit;

namespace PCOptimizer.Tests;

/// <summary>Gravação atómica e deteção de ficheiro estragado/ilegível (P2/P3/P4 da auditoria).</summary>
public class JsonFileTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "pcopt-json-" + Guid.NewGuid().ToString("N")[..8]);
    string F(string name) => System.IO.Path.Combine(_dir, name);

    public JsonFileTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Missing_file_reads_as_Missing()
    {
        var r = JsonFile.Read<List<int>>(F("nope.json"));
        Assert.Equal(JsonReadKind.Missing, r.Kind);
        Assert.Null(r.Value);
    }

    [Fact]
    public void Write_then_read_roundtrips_and_leaves_no_tmp()
    {
        var p = F("ok.json");
        JsonFile.Write(p, new List<int> { 1, 2, 3 });
        var r = JsonFile.Read<List<int>>(p);
        Assert.Equal(JsonReadKind.Ok, r.Kind);
        Assert.Equal(new[] { 1, 2, 3 }, r.Value);
        Assert.False(File.Exists(p + ".tmp"));
    }

    [Fact]
    public void Corrupt_file_goes_to_bad_and_reports_Corrupt()
    {
        var p = F("bad.json");
        File.WriteAllText(p, "{ isto não é json");
        var r = JsonFile.Read<List<int>>(p);
        Assert.Equal(JsonReadKind.Corrupt, r.Kind);
        Assert.Null(r.Value);
        Assert.False(File.Exists(p));          // movido
        Assert.True(File.Exists(p + ".bad"));  // guardado para o suporte
    }

    [Fact]
    public void Unreadable_file_reports_Unreadable_so_the_caller_wont_overwrite()
    {
        var p = F("locked.json");
        File.WriteAllText(p, "[1,2,3]");
        using var hold = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None);
        var r = JsonFile.Read<List<int>>(p);
        Assert.Equal(JsonReadKind.Unreadable, r.Kind);
    }
}
