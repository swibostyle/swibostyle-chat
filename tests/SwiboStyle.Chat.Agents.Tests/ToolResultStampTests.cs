using SwiboStyle.Chat.Agents;

namespace SwiboStyle.Chat.Agents.Tests;

public class ToolResultStampTests
{
    [Fact]
    public void 外形の刻印は実行できた回数と時刻を1行で添える()
    {
        var stamped = ToolResultStamp.Append("登録しました：…", "write_record", 2,
            new DateTimeOffset(2026, 8, 18, 11, 45, 41, TimeSpan.FromHours(9)));

        Assert.StartsWith("登録しました：…", stamped);
        Assert.Contains("このターンで 2 回目の write_record", stamped);
        Assert.Contains("11:45:41", stamped);
    }

    [Fact]
    public void 外形の刻印は結果区分をモデルにも見せる()
    {
        var at = new DateTimeOffset(2026, 8, 18, 11, 45, 41, TimeSpan.FromHours(9));

        Assert.Contains("（完了・このターンで 1 回目の noop", ToolResultStamp.Append("ok", "noop", 1, at, ToolStatus.Ok));
        Assert.Contains("（エラー・このターンで 1 回目の reserve_book",
            ToolResultStamp.Append("だめ", "reserve_book", 1, at, ToolStatus.Error));
        Assert.Contains("（完了・注意・このターンで 1 回目の reserve_book",
            ToolResultStamp.Append("短縮した", "reserve_book", 1, at, ToolStatus.Warning));

        Assert.Contains(ToolStatusText.Label(ToolStatus.Skipped), ToolResultStamp.Append("x", "noop", 1, at, ToolStatus.Skipped));

        Assert.Equal(ToolResultStamp.Append("ok", "noop", 1, at),
            ToolResultStamp.Append("ok", "noop", 1, at, null));
        Assert.Contains("（このターンで 1 回目の noop", ToolResultStamp.Append("ok", "noop", 1, at, null));
    }

    [Fact]
    public void 結果区分の表示語は1箇所から出る()
    {
        Assert.Equal("完了", ToolStatusText.Label(ToolStatus.Ok));
        Assert.Equal("完了・注意", ToolStatusText.Label(ToolStatus.Warning));
        Assert.Equal("未実行", ToolStatusText.Label(ToolStatus.Skipped));
        Assert.Equal("エラー", ToolStatusText.Label(ToolStatus.Error));
        Assert.Equal("未実行", ToolStatusText.Label((ToolStatus)999));
    }
}
