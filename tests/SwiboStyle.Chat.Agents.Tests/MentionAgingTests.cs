using SwiboStyle.Chat.Agents;

namespace SwiboStyle.Chat.Agents.Tests;

public class MentionAgingTests
{
    [Fact]
    public void 閾値未満は注記しない()
        => Assert.Null(MentionAging.Notice(30 * 60, 60));

    [Fact]
    public void 閾値0以下は注記しない()
        => Assert.Null(MentionAging.Notice(999_999, 0));

    [Fact]
    public void 閾値以上_2時間未満は少し前()
    {
        var s = MentionAging.Notice(70 * 60, 60);
        Assert.NotNull(s);
        Assert.Contains("少し前", s);
    }

    [Fact]
    public void 数時間前は時間で示す()
    {
        var s = MentionAging.Notice(3 * 3600, 60);
        Assert.Contains("約3時間前", s!);
    }

    [Fact]
    public void 一日を超えたら日数で言う()
    {
        var s = MentionAging.Notice(30 * 3600, 60);
        Assert.Contains("約1日前", s!);
    }

    [Fact]
    public void 何十日も前は日数で_二ヶ月を超えたら月数で言う()
    {
        Assert.Equal("約40日前", MentionAging.AgeLabel(40L * 24 * 3600));
        Assert.Equal("約2ヶ月前", MentionAging.AgeLabel(75L * 24 * 3600));
    }
}
