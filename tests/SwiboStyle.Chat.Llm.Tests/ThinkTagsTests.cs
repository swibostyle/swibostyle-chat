using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class ThinkTagsTests
{
    [Fact]
    public void thinkタグを本文から除く()
    {
        var raw = "<think>在庫が少ない。発注すべき。</think>はい、発注します。";
        Assert.Equal("はい、発注します。", ThinkTags.Strip(raw));
    }

    [Fact]
    public void thinkingタグも本文から除きReasoningに入る()
    {
        var raw = "<thinking>在庫2冊は少なめ</thinking>発注を開始します。";
        var (reasoning, answer) = ThinkTags.Split(raw);
        Assert.Equal("在庫2冊は少なめ", reasoning);
        Assert.Equal("発注を開始します。", answer);
    }

    [Fact]
    public void 大文字小文字を無視する()
    {
        var raw = "<THINKING>考え中</THINKING>結論です。";
        Assert.Equal("結論です。", ThinkTags.Strip(raw));
    }

    [Fact]
    public void 属性付きタグも剥がれる()
    {
        var raw = "<thinking mode=\"deep\">考え中</thinking>結論です。";
        Assert.Equal("結論です。", ThinkTags.Strip(raw));
    }

    [Fact]
    public void 閉じタグが無くても末尾まで思考として拾う()
    {
        var raw = "前置き<thinking>ここで切れた";
        var (reasoning, answer) = ThinkTags.Split(raw);
        Assert.Equal("ここで切れた", reasoning);
        Assert.Equal("前置き", answer);
    }

    [Fact]
    public void 本文中の単語thinkやthinkingは巻き込まない()
    {
        var raw = "I think about thinking carefully. 結論です。";
        Assert.Equal(raw, ThinkTags.Strip(raw));
    }

    [Fact]
    public void タグが無ければ素通し()
    {
        var (reasoning, answer) = ThinkTags.Split("こんにちは。");
        Assert.Equal("", reasoning);
        Assert.Equal("こんにちは。", answer);
    }

    [Fact]
    public void 複数ブロックを連結する()
    {
        var raw = "<think>A</think>本文1<thinking>B</thinking>本文2";
        var (reasoning, answer) = ThinkTags.Split(raw);
        Assert.Contains("A", reasoning);
        Assert.Contains("B", reasoning);
        Assert.Equal("本文1本文2", answer);
    }
}
