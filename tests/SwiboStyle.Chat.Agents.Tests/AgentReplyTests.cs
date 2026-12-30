using SwiboStyle.Chat.Agents;

namespace SwiboStyle.Chat.Agents.Tests;

public class AgentReplyTests
{
    [Fact]
    public void 思考ブロックを本文から除く()
    {
        var raw = "<think>予約が入っている。取り置くべき。</think>はい、取り置きます。";
        Assert.Equal("はい、取り置きます。", AgentReply.Clean(raw));
    }

    [Fact]
    public void 思考と本文に分ける()
    {
        var raw = "<think>在庫48冊は少なめ</think>発注を開始します。";
        var (reasoning, answer) = AgentReply.Split(raw);
        Assert.Equal("在庫48冊は少なめ", reasoning);
        Assert.Equal("発注を開始します。", answer);
    }

    [Fact]
    public void 閉じていない思考も思考として拾い本文から外す()
    {
        var raw = "前置き<think>ここで切れた";
        var (reasoning, answer) = AgentReply.Split(raw);
        Assert.Equal("ここで切れた", reasoning);
        Assert.Equal("前置き", answer);
    }

    [Fact]
    public void 複数の思考ブロックを連結する()
    {
        var raw = "<think>A</think>本文1<think>B</think>本文2";
        var (reasoning, answer) = AgentReply.Split(raw);
        Assert.Contains("A", reasoning);
        Assert.Contains("B", reasoning);
        Assert.Equal("本文1本文2", answer);
    }

    [Fact]
    public void 思考が無ければ本文そのまま_思考は空()
    {
        var (reasoning, answer) = AgentReply.Split("こんにちは。");
        Assert.Equal("", reasoning);
        Assert.Equal("こんにちは。", answer);
    }
}
