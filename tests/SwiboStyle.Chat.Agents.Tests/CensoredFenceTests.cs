using SwiboStyle.Chat.Agents;

namespace SwiboStyle.Chat.Agents.Tests;

public class CensoredFenceTests
{
    [Fact]
    public void StripTokensは字句だけを剥ぎ中身を残す()
    {
        Assert.Equal("noop{}", CensoredFence.StripTokens("</censored>\nnoop{}").Trim());
        Assert.Equal("中身", CensoredFence.StripTokens("<censored>中身</censored>"));
        Assert.Equal("x", CensoredFence.StripTokens("<CENSORED exec=\"ok\">x</ Censored >"));
        Assert.Equal("<censoredX>y</censoredX>", CensoredFence.StripTokens("<censoredX>y</censoredX>"));
    }

    [Fact]
    public void RemoveForModelはフェンスを中身ごと除去しマーカーを残さない()
    {
        var body = $"確認するね。\n{CensoredFence.Wrap("🔧 noop {}", FenceExec.Skipped)}\nまた明日。";
        var forModel = CensoredFence.RemoveForModel(body);

        Assert.Contains("確認するね。", forModel);
        Assert.Contains("また明日。", forModel);
        Assert.DoesNotContain("noop", forModel);
        Assert.DoesNotContain("censored", forModel);
    }

    [Fact]
    public void RemoveForModelは閉じない開きを末尾まで封印する()
    {
        var forModel = CensoredFence.RemoveForModel("発話です。\n<censored>\n方言の断片\nまだ続く断片");

        Assert.Equal("発話です。", forModel);
    }

    [Fact]
    public void RemoveForModelは孤立字句も削除する()
    {
        var forModel = CensoredFence.RemoveForModel("これは </censored> 混入例。");

        Assert.DoesNotContain("censored", forModel);
        Assert.Contains("これは", forModel);
        Assert.Contains("混入例。", forModel);
    }

    [Fact]
    public void Wrapは中身からも字句を剥ぐ()
    {
        var wrapped = CensoredFence.Wrap("断片</censored>続き", FenceExec.Error);
        var segments = CensoredFence.Segments(wrapped);

        var fence = Assert.Single(segments);
        Assert.True(fence.Fenced);
        Assert.Equal("断片続き", fence.Text);
        Assert.Equal(FenceExec.Error, fence.Exec);
    }

    [Fact]
    public void Segmentsは平文とフェンスを区分し処遇属性を読む()
    {
        var body = $"前の発話。{CensoredFence.Wrap("🔧 read_hoge {}", FenceExec.Error)}後の発話。";
        var segments = CensoredFence.Segments(body);

        Assert.Equal(3, segments.Count);
        Assert.False(segments[0].Fenced);
        Assert.Contains("前の発話。", segments[0].Text);
        Assert.True(segments[1].Fenced);
        Assert.Equal(FenceExec.Error, segments[1].Exec);
        Assert.Contains("read_hoge", segments[1].Text);
        Assert.False(segments[2].Fenced);
        Assert.Contains("後の発話。", segments[2].Text);
    }

    [Fact]
    public void Segmentsは閉じない開きを末尾までのフェンスとして返す()
    {
        var segments = CensoredFence.Segments("発話。<censored exec=\"skipped\">断片が続く");

        Assert.Equal(2, segments.Count);
        Assert.True(segments[1].Fenced);
        Assert.Equal(FenceExec.Skipped, segments[1].Exec);
        Assert.Contains("断片が続く", segments[1].Text);
    }

    [Fact]
    public void 属性なしフェンスはExecがNoneになる()
    {
        var segments = CensoredFence.Segments("<censored>引用したい方言</censored>");

        var fence = Assert.Single(segments);
        Assert.Equal(FenceExec.None, fence.Exec);
        Assert.DoesNotContain("引用したい方言", CensoredFence.RemoveForModel("<censored>引用したい方言</censored>"));
    }

    [Fact]
    public void 複数フェンスは独立に区分され間の散文が残る()
    {
        var body = $"A{CensoredFence.Wrap("x", FenceExec.Ok)}B{CensoredFence.Wrap("y", FenceExec.Skipped)}C";

        var segments = CensoredFence.Segments(body);
        Assert.Equal(5, segments.Count);
        Assert.Equal(FenceExec.Ok, segments[1].Exec);
        Assert.Equal(FenceExec.Skipped, segments[3].Exec);

        var forModel = CensoredFence.RemoveForModel(body);
        Assert.Contains("A", forModel);
        Assert.Contains("B", forModel);
        Assert.Contains("C", forModel);
        Assert.DoesNotContain("x", forModel);
        Assert.DoesNotContain("y", forModel);
    }

    [Fact]
    public void Containsは字句の有無だけを見る()
    {
        Assert.True(CensoredFence.Contains("<censored>x</censored>"));
        Assert.True(CensoredFence.Contains("孤立 </censored> でも真"));
        Assert.False(CensoredFence.Contains("普通の本文"));
        Assert.False(CensoredFence.Contains(null));
    }

    [Theory]
    [InlineData("</cen</censored>sored>hidden")]
    [InlineData("<</censored>/censored>hidden")]
    [InlineData("</cen</cen</censored>sored>sored>hidden")]
    public void 字句の中に字句を挟んでも中から閉じられない(string fragment)
    {
        var wrapped = CensoredFence.Wrap(fragment, FenceExec.Sealed);

        Assert.DoesNotContain("hidden", CensoredFence.RemoveForModel("前 " + wrapped + " 後"));
        Assert.Single(CensoredFence.FenceSpans(wrapped));
        Assert.False(CensoredFence.Contains(CensoredFence.StripTokens(fragment)));
    }
}
