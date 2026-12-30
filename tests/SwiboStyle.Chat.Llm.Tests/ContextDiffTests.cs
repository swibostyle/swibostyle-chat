using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class ContextDiffTests
{
    private static (string, string) Sys(string content) => ("system", content);
    private static (string, string) User(string content) => ("user", content);

    [Fact]
    public void 純延長はnull_メッセージ追加()
    {
        var prev = new[] { Sys("役割"), User("こんにちは") };
        var next = new[] { Sys("役割"), User("こんにちは"), User("追加の発言") };
        Assert.Null(ContextDiff.FirstDivergence(prev, next));
    }

    [Fact]
    public void 末尾メッセージへの追記は_appendedとして区別される()
    {
        var prev = new[] { Sys("役割"), User("こんにちは") };
        var next = new[] { Sys("役割"), User("こんにちは。続きです") };
        var div = ContextDiff.FirstDivergence(prev, next);
        Assert.NotNull(div);
        Assert.Equal(1, div.MessageIndex);
        Assert.Equal("こんにちは".Length, div.CharIndex);
        Assert.Equal("appended", div.Reason);
    }

    [Fact]
    public void 完全一致もnull()
    {
        var msgs = new[] { Sys("役割"), User("こんにちは") };
        Assert.Null(ContextDiff.FirstDivergence(msgs, msgs));
    }

    [Fact]
    public void 先頭システム文の変化は文字位置つきで検出される()
    {
        var prev = new[] { Sys("役割です。メモ：Aの調子が良い"), User("x") };
        var next = new[] { Sys("役割です。メモ：Bの調子が良い"), User("x") };
        var div = ContextDiff.FirstDivergence(prev, next);
        Assert.NotNull(div);
        Assert.Equal(0, div.MessageIndex);
        Assert.Equal("役割です。メモ：".Length, div.CharIndex);
        Assert.Equal("content", div.Reason);
    }

    [Fact]
    public void 途中メッセージの消失は_removedとして検出される()
    {
        var prev = new[] { Sys("役割"), User("古い行"), User("新しい行") };
        var shorter = new[] { Sys("役割"), User("古い行") };
        var div = ContextDiff.FirstDivergence(prev, shorter);
        Assert.NotNull(div);
        Assert.Equal(2, div.MessageIndex);
        Assert.Equal("removed", div.Reason);
    }

    [Fact]
    public void ロール相違は文字比較せず_roleとして検出される()
    {
        var prev = new[] { Sys("役割"), User("本文") };
        var next = new[] { Sys("役割"), Sys("本文") };
        var div = ContextDiff.FirstDivergence(prev, next);
        Assert.NotNull(div);
        Assert.Equal(1, div.MessageIndex);
        Assert.Equal("role", div.Reason);
    }

    [Fact]
    public void 正規形射影はツールコールと画像の差分を比較に含める()
    {
        var plain = new LlmChatMessage("assistant", "確認します");
        var withCall = plain with { ToolCalls = [new LlmToolCall("c1", "read_stock", "{}")] };
        var withOtherArgs = plain with { ToolCalls = [new LlmToolCall("c1", "read_stock", "{\"spot\":\"A\"}")] };
        Assert.NotEqual(ContextDiff.Canonical(plain), ContextDiff.Canonical(withCall));
        Assert.NotEqual(ContextDiff.Canonical(withCall), ContextDiff.Canonical(withOtherArgs));

        var img1 = new LlmChatMessage("user", "写真です", ImageDataUrls: ["data:image/jpeg;base64,AAAA"]);
        var img2 = new LlmChatMessage("user", "写真です", ImageDataUrls: ["data:image/jpeg;base64,BBBB"]);
        Assert.NotEqual(ContextDiff.Canonical(img1), ContextDiff.Canonical(img2));
        Assert.Equal(ContextDiff.Canonical(img1), ContextDiff.Canonical(img1 with { }));

        var result1 = new LlmChatMessage("tool", "42%", ToolCallId: "c1", ToolName: "read_stock");
        var result2 = new LlmChatMessage("tool", "42%", ToolCallId: "c2", ToolName: "read_stock");
        Assert.NotEqual(ContextDiff.Canonical(result1), ContextDiff.Canonical(result2));

        Assert.Equal(("assistant", "確認します"), ContextDiff.Canonical(plain));
    }

    [Fact]
    public void 末尾以外のメッセージへの追記は相違として検出される()
    {
        var prev = new[] { Sys("役割"), User("x") };
        var next = new[] { Sys("役割に追記"), User("x") };
        var div = ContextDiff.FirstDivergence(prev, next);
        Assert.NotNull(div);
        Assert.Equal(0, div.MessageIndex);
        Assert.Equal("役割".Length, div.CharIndex);
        Assert.Equal("content", div.Reason);
    }

    [Fact]
    public void ツール定義の正規形は集合と説明とスキーマの変化を映す()
    {
        var schema = new { type = "object" };
        var a = new LlmToolSpec("read_stock", "在庫数を読む", schema);
        var b = new LlmToolSpec("post_message", "投稿する", schema);

        var baseline = ContextDiff.CanonicalTools([a, b]);
        Assert.Equal(baseline, ContextDiff.CanonicalTools([a, b]));
        Assert.NotEqual(baseline, ContextDiff.CanonicalTools([a]));
        Assert.NotEqual(baseline, ContextDiff.CanonicalTools([b, a]));
        Assert.NotEqual(baseline, ContextDiff.CanonicalTools(
            [a with { Description = "在庫数を読む（短縮）" }, b]));
        Assert.NotEqual(baseline, ContextDiff.CanonicalTools(
            [a with { ParametersSchema = new { type = "object", required = new[] { "spot" } } }, b]));

        Assert.Contains("read_stock#", baseline);
        Assert.Contains("post_message#", baseline);

        Assert.Equal("", ContextDiff.CanonicalTools(null));
        Assert.NotEqual("", baseline);
    }

    [Fact]
    public void 思考だけが違うメッセージを一致と誤判定しない()
    {
        var calls = new[] { new LlmToolCall("c1", "read_stock", "{}") };
        var a = new LlmChatMessage("assistant", null, calls, Reasoning: "書架を見てくる");
        var b = a with { Reasoning = "気温を見てくる" };

        Assert.NotEqual(ContextDiff.Canonical(a), ContextDiff.Canonical(b));
        Assert.Equal(ContextDiff.Canonical(a), ContextDiff.Canonical(a with { }));

        var plain = new LlmChatMessage("assistant", "同じ本文");
        Assert.NotEqual(ContextDiff.Canonical(plain), ContextDiff.Canonical(plain with { Reasoning = "考えた" }));
    }
}
