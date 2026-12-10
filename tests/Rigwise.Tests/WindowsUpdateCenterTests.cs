using Rigwise.Core;
using Rigwise.Core.Diagnostics;
using Xunit;

namespace Rigwise.Tests;

[Collection("loc")]
public class WindowsUpdateCenterTests
{
    static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Local);
    static string Iso(DateTime local) => local.ToUniversalTime().ToString("o");

    [Fact]
    public void Parses_history_newest_first_with_kb_and_result()
    {
        var json = $$"""
            {"lastSearch":"{{Iso(Now.AddDays(-1))}}","lastInstall":null,"pausedUntil":null,"noAutoUpdate":null,
             "history":[{"title":"2026-11 Atualização cumulativa (KB5012345)","date":"{{Iso(Now.AddDays(-20))}}","result":2},
                        {"title":"Definições do Defender - KB2267602","date":"{{Iso(Now.AddDays(-2))}}","result":4}]}
            """;
        var s = WindowsUpdateCenter.Parse(json, false, Now);
        Assert.True(s.HistoryRead);
        Assert.Equal(2, s.History.Count);
        Assert.Equal("KB2267602", s.History[0].Kb);
        Assert.Equal(UpdateResult.Failed, s.History[0].Result);
        Assert.Equal(UpdateResult.Succeeded, s.History[1].Result);
        Assert.Contains(s.Advice, f => f.Severity == Severity.Warning && f.Description.Contains("KB2267602"));
    }

    [Fact]
    public void Single_object_history_from_powershell_is_a_list_of_one()
    {
        var json = $$$"""{"history":{"title":"Update X","date":"{{{Iso(Now.AddDays(-1))}}}","result":2}}""";
        Assert.Single(WindowsUpdateCenter.Parse(json, null, Now).History);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("isto não é json")]
    [InlineData("[1,2,3]")]
    [InlineData("""{"history":[{"title":"","date":"x","result":"y"}],"lastSearch":"ontem"}""")]
    public void Garbage_gives_unknown_not_invented_values(string? json)
    {
        var s = WindowsUpdateCenter.Parse(json, null, Now);
        Assert.Empty(s.History);
        Assert.Null(s.LastSearch);
        Assert.Null(s.RebootPending);
        Assert.Empty(s.Advice); // sem leitura não há conselhos inventados
    }

    [Fact]
    public void Reboot_pending_is_advice_never_an_action()
    {
        var f = Assert.Single(WindowsUpdateCenter.Advise(true, Now, null, null, Array.Empty<UpdateEntry>(), Now));
        Assert.Equal(Severity.Warning, f.Severity);
        Assert.Empty(f.Actions);
    }

    [Fact]
    public void A_failure_later_fixed_is_not_reported()
    {
        var h = new[]
        {
            new UpdateEntry(Now.AddDays(-1), "Cumulativa", "KB1", UpdateResult.Succeeded),
            new UpdateEntry(Now.AddDays(-3), "Cumulativa", "KB1", UpdateResult.Failed),
            new UpdateEntry(Now.AddDays(-60), "Antiga", "KB2", UpdateResult.Failed), // fora dos 30 dias
        };
        Assert.Empty(WindowsUpdateCenter.Advise(false, Now, null, null, h, Now));
    }

    [Fact]
    public void Stale_search_warns_unless_paused()
    {
        Assert.Single(WindowsUpdateCenter.Advise(false, Now.AddDays(-20), null, null, Array.Empty<UpdateEntry>(), Now));
        var paused = WindowsUpdateCenter.Advise(false, Now.AddDays(-20), Now.AddDays(5), null, Array.Empty<UpdateEntry>(), Now);
        Assert.Single(paused);
        Assert.Equal(Severity.Info, paused[0].Severity);
    }

    [Fact]
    public void Policy_disabling_updates_is_critical()
    {
        var f = WindowsUpdateCenter.Advise(null, null, null, true, Array.Empty<UpdateEntry>(), Now);
        Assert.Equal(Severity.Critical, Assert.Single(f).Severity);
    }
}
