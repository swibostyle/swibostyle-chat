using SwiboStyle.Chat.Agents;

namespace SwiboStyle.Chat.Agents.Tests;

public class ToolNameMatchTests
{
    private static readonly string[] Known = ["noop", "reserve_book", "search_books", "write_record"];

    [Fact]
    public void 短い名前は距離1までしか寄せない()
    {
        Assert.Empty(ToolNameMatch.Suggest(Known, "note"));
        Assert.Equal(1, ToolNameMatch.SuggestDistanceFor("nop"));
        Assert.Equal(2, ToolNameMatch.SuggestDistanceFor("write_recor"));
    }
}
