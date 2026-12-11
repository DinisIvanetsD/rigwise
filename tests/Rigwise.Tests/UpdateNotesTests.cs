using Rigwise.Core.Updates;
using Xunit;

namespace Rigwise.Tests;

public class UpdateNotesTests
{
    [Fact]
    public void PlainNotes_strips_markdown_and_joins_wrapped_bullets()
    {
        var md = "## Novidades\r\n\r\n- **App mais simples:** o menu passa a ter 5 entradas,\r\n  com página \"Mais\".\r\n- `Otimizar` com um botão.\r\n";
        Assert.Equal("Novidades\n\n• App mais simples: o menu passa a ter 5 entradas, com página \"Mais\".\n• Otimizar com um botão.",
            Updater.PlainNotes(md));
    }
}
