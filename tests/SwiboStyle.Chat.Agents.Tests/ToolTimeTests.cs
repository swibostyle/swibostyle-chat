using SwiboStyle.Chat.Agents;

namespace SwiboStyle.Chat.Agents.Tests;

public class ToolTimeTests
{
    private static readonly DateTimeOffset Noon = new(2026, 6, 26, 12, 0, 0, TimeSpan.FromHours(9));
    private static readonly TimeProvider Clock = new FixedTimeProvider(Noon);

    private static long Parse(string raw) => ToolTime.ParseInstant(raw, Clock) ?? throw new Exception($"未解釈: {raw}");

    [Theory]
    [InlineData("-2min", -120)]
    [InlineData("-30s", -30)]
    [InlineData("-1h", -3600)]
    [InlineData("-3d", -3 * 86400)]
    [InlineData("+5m", 5 * 60)]
    [InlineData("+2hours", 2 * 3600)]
    [InlineData("-1 day", -86400)]
    public void 相対指定は現在からのオフセット(string raw, long deltaSeconds)
        => Assert.Equal(Noon.ToUnixTimeSeconds() + deltaSeconds, Parse(raw));

    [Theory]
    [InlineData("now")]
    [InlineData("今")]
    public void nowと今は現在(string raw)
        => Assert.Equal(Noon.ToUnixTimeSeconds(), Parse(raw));

    [Fact]
    public void HHmmは当日その時刻をJSTで解釈()
    {
        var expected = new DateTimeOffset(2026, 6, 26, 9, 30, 0, TimeSpan.FromHours(9)).ToUnixTimeSeconds();
        Assert.Equal(expected, Parse("09:30"));
    }

    [Theory]
    [InlineData("2026-06-26 14:30")]
    [InlineData("2026-06-26T14:30:00")]
    public void 絶対日時はJSTで解釈(string raw)
    {
        var expected = new DateTimeOffset(2026, 6, 26, 14, 30, 0, TimeSpan.FromHours(9)).ToUnixTimeSeconds();
        Assert.Equal(expected, Parse(raw));
    }

    [Fact]
    public void 日付のみは0時として解釈()
    {
        var expected = new DateTimeOffset(2026, 6, 26, 0, 0, 0, TimeSpan.FromHours(9)).ToUnixTimeSeconds();
        Assert.Equal(expected, Parse("2026-06-26"));
    }

    [Fact]
    public void オフセット付きISOはそのまま尊重()
    {
        var expected = new DateTimeOffset(2026, 6, 26, 14, 30, 0, TimeSpan.FromHours(0)).ToUnixTimeSeconds();
        Assert.Equal(expected, Parse("2026-06-26T14:30:00+00:00"));
        Assert.Equal(expected, Parse("2026-06-26T14:30:00Z"));
    }

    [Fact]
    public void 全桁数字はUnix秒として後方互換()
    {
        long ts = Noon.ToUnixTimeSeconds();
        Assert.Equal(ts, Parse(ts.ToString()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("そのうち")]
    [InlineData("-5xyz")]
    [InlineData("25:99")]
    public void 不正入力はnull(string? raw)
        => Assert.Null(ToolTime.ParseInstant(raw, Clock));

    [Theory]
    [InlineData("06/26 14:30")]
    [InlineData("12/31 23:50")]
    public void 年なし日付は弾く_host現在年依存で年跨ぎがズレるため(string raw)
        => Assert.Null(ToolTime.ParseInstant(raw, Clock));

    [Theory]
    [InlineData("14:30", true)]
    [InlineData("9:00", true)]
    [InlineData("2026-06-26 14:30", false)]
    [InlineData("-2min", false)]
    [InlineData(null, false)]
    public void IsClockTimeは時刻のみ判定(string? raw, bool expected)
        => Assert.Equal(expected, ToolTime.IsClockTime(raw));
}
