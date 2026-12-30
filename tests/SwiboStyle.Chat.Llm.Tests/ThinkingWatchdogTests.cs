using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class ThinkingWatchdogTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(600);
    private const int Chars = 12000;

    [Fact]
    public void 分量超過は時間に関わらず切る()
    {
        Assert.True(ThinkingWatchdog.Spiralled(Chars + 1, TimeSpan.Zero, Chars, Budget));
    }

    [Fact]
    public void 少ない分量は時間をどれだけ超えても切らない()
    {
        Assert.False(ThinkingWatchdog.Spiralled(700, TimeSpan.FromHours(1), Chars, Budget));
    }

    [Fact]
    public void 分量が怪しい領域に入ってからは時間が裏付けとして効く()
    {
        var suspicious = (int)(Chars * ThinkingWatchdog.TimeGateCharRatio) + 1;
        Assert.True(ThinkingWatchdog.Spiralled(suspicious, Budget + TimeSpan.FromSeconds(1), Chars, Budget));
        Assert.False(ThinkingWatchdog.Spiralled(suspicious, Budget - TimeSpan.FromSeconds(1), Chars, Budget));
    }

    [Fact]
    public void 分量予算が無効なら時間が唯一の防御として単独で効く()
    {
        Assert.True(ThinkingWatchdog.Spiralled(10, Budget + TimeSpan.FromSeconds(1), charBudget: 0, Budget));
        Assert.False(ThinkingWatchdog.Spiralled(10, Budget - TimeSpan.FromSeconds(1), charBudget: 0, Budget));
    }

    [Fact]
    public void 両方が無効なら切らない()
    {
        Assert.False(ThinkingWatchdog.Spiralled(999999, TimeSpan.FromHours(9), charBudget: 0, TimeSpan.Zero));
    }
}
