using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LocalFallbackPromptReducerTests
{
    private static readonly LlmToolSpec LongTool = new(
        "get_stock",
        "指定した棚・項目の最新の在庫数を取得する。貸出・返却・予約などに対応し、鮮度（観測時刻）も併せて返す。",
        new { type = "object" });

    [Fact]
    public void ツール説明は先頭1文_上限80字に短縮される()
    {
        var (_, tools) = LocalFallbackPromptReducer.Reduce([new("user", "hi")], [LongTool]);

        var reduced = Assert.Single(tools!);
        Assert.Equal("指定した棚・項目の最新の在庫数を取得する。", reduced.Description);
        Assert.True(reduced.Description.Length <= 80);
    }

    [Fact]
    public void 先頭systemはLocal専用文言に差し替わり骨子だけ抽出される()
    {
        var original = "あなたは図書館の案内係の「太郎」（メンションID @taro）です。担当館は「中央館」。\n現在時刻は 2026-07-10 10:00 です。\n\n# あなたの立場\n- 職種：司書";
        var messages = new List<LlmChatMessage> { new("system", original), new("user", "調子はどう？") };

        var (reduced, _) = LocalFallbackPromptReducer.Reduce(messages, null);

        var sys = reduced[0];
        Assert.Equal("system", sys.Role);
        Assert.Contains("太郎", sys.Content);
        Assert.Contains("@taro", sys.Content);
        Assert.DoesNotContain("# あなたの立場", sys.Content);
        Assert.Contains("最終応答は1メッセージだけ", sys.Content);
        Assert.Contains("同じ文・段落を繰り返さない", sys.Content);
        Assert.Contains("tool_result に無い事実を推論しない", sys.Content);
        Assert.Contains("添付画像がある場合はその内容を直接確認して報告する", sys.Content);
    }

    [Fact]
    public void 禁止推論の文面は指定したときだけ入る()
    {
        var options = new LocalFallbackPromptOptions { ForbiddenInference = "[禁止推論]\n- 天気から営業時間を推論しない。" };
        var (reduced, _) = LocalFallbackPromptReducer.Reduce([new("user", "hi")], null, options);
        var (plain, _) = LocalFallbackPromptReducer.Reduce([new("user", "hi")], null);

        var sys = reduced[0];
        Assert.Contains("[禁止推論]", sys.Content);
        Assert.Contains("天気から営業時間を推論しない。", sys.Content);
        Assert.DoesNotContain("[禁止推論]", plain[0].Content);
    }

    [Fact]
    public void 起動文_末尾userは無条件で全文維持される()
    {
        var longTrigger = new string('あ', 1000);
        var messages = new List<LlmChatMessage>
        {
            new("system", "system"),
            new("user", longTrigger),
        };

        var (reduced, _) = LocalFallbackPromptReducer.Reduce(messages, null);

        var trigger = Assert.Single(reduced, m => m.Role == "user");
        Assert.Equal(longTrigger, trigger.Content);
    }

    [Fact]
    public void 古い通常会話は直近件数を超えると切り捨てられる()
    {
        var messages = new List<LlmChatMessage> { new("system", "system") };
        for (var i = 0; i < 20; i++)
            messages.Add(new LlmChatMessage("assistant", $"発言{i}"));
        messages.Add(new LlmChatMessage("user", "起動文"));

        var (reduced, _) = LocalFallbackPromptReducer.Reduce(messages, null);

        var kept = reduced.Where(m => m.Content is { Length: > 0 } c && c.StartsWith("発言")).ToList();
        Assert.Equal(6, kept.Count);
        Assert.Equal("発言19", kept.Last().Content);
        Assert.DoesNotContain(reduced, m => m.Content == "発言0");
    }

    [Fact]
    public void 通常会話1件あたり300字を超える本文は切り詰められる()
    {
        var longText = new string('x', 500);
        var messages = new List<LlmChatMessage>
        {
            new("system", "system"),
            new("assistant", longText),
            new("user", "起動文"),
        };

        var (reduced, _) = LocalFallbackPromptReducer.Reduce(messages, null);

        var normal = Assert.Single(reduced, m => m.Role == "assistant");
        Assert.True(normal.Content!.Length < longText.Length);
        Assert.EndsWith("…", normal.Content);
    }

    [Fact]
    public void tool_callとtool_resultはペア単位で台帳化され古いペアは捨てられる()
    {
        var messages = new List<LlmChatMessage> { new("system", "system") };
        for (var i = 0; i < 6; i++)
        {
            var call = new LlmToolCall($"call_{i}", $"tool_{i}", $"{{\"n\":{i}}}");
            messages.Add(new LlmChatMessage("assistant", null, ToolCalls: [call]));
            messages.Add(new LlmChatMessage("tool", $"result_{i}", ToolCallId: call.Id, ToolName: call.Name));
        }
        messages.Add(new LlmChatMessage("user", "起動文"));

        var (reduced, _) = LocalFallbackPromptReducer.Reduce(messages, null);

        var ledger = Assert.Single(reduced, m => m.Content is { } c && c.StartsWith("[直近ツール実行]"));
        Assert.DoesNotContain("tool_0", ledger.Content);
        Assert.DoesNotContain("tool_1", ledger.Content);
        for (var i = 2; i < 6; i++)
        {
            Assert.Contains($"tool_{i}", ledger.Content);
            Assert.Contains($"result_{i}", ledger.Content);
        }
        Assert.DoesNotContain(reduced, m => m.Role == "tool");
        Assert.DoesNotContain(reduced, m => m.Role == "assistant" && m.ToolCalls is { Count: > 0 });
    }

    [Fact]
    public void 別ラウンドが同じToolCallIdを再利用しても後勝ちで消えない()
    {
        var callA = new LlmToolCall("call_0", "tool_a", "{}");
        var callB = new LlmToolCall("call_0", "tool_b", "{}");
        var messages = new List<LlmChatMessage>
        {
            new("system", "system"),
            new("assistant", null, ToolCalls: [callA]),
            new("tool", "結果A", ToolCallId: callA.Id, ToolName: callA.Name),
            new("assistant", null, ToolCalls: [callB]),
            new("tool", "結果B", ToolCallId: callB.Id, ToolName: callB.Name),
            new("user", "起動文"),
        };

        var (reduced, _) = LocalFallbackPromptReducer.Reduce(messages, null);

        var ledger = Assert.Single(reduced, m => m.Content is { } c && c.StartsWith("[直近ツール実行]"));
        Assert.Contains("tool_a", ledger.Content);
        Assert.Contains("結果A", ledger.Content);
        Assert.Contains("tool_b", ledger.Content);
        Assert.Contains("結果B", ledger.Content);
    }

    [Fact]
    public void 同一assistantの複数callは出現順どおりtoolメッセージと対応付く()
    {
        var call0 = new LlmToolCall("call_0", "tool_x", "{}");
        var call1 = new LlmToolCall("call_1", "tool_y", "{}");
        var messages = new List<LlmChatMessage>
        {
            new("system", "system"),
            new("assistant", null, ToolCalls: [call0, call1]),
            new("tool", "結果X", ToolCallId: call0.Id, ToolName: call0.Name),
            new("tool", "結果Y", ToolCallId: call1.Id, ToolName: call1.Name),
            new("user", "起動文"),
        };

        var (reduced, _) = LocalFallbackPromptReducer.Reduce(messages, null);

        var ledger = Assert.Single(reduced, m => m.Content is { } c && c.StartsWith("[直近ツール実行]"));
        Assert.Contains("tool_x", ledger.Content);
        Assert.Contains("結果X", ledger.Content);
        Assert.Contains("tool_y", ledger.Content);
        Assert.Contains("結果Y", ledger.Content);
    }

    [Fact]
    public void 最新の画像つきメッセージだけ画像データが維持される()
    {
        var messages = new List<LlmChatMessage>
        {
            new("system", "system"),
            new("user", "古い画像", ImageDataUrls: ["data:image/png;base64,OLD"]),
            new("assistant", "了解"),
            new("user", "最新の画像", ImageDataUrls: ["data:image/png;base64,NEW1", "data:image/png;base64,NEW2"]),
        };

        var (reduced, _) = LocalFallbackPromptReducer.Reduce(messages, null);

        var oldImageMsg = Assert.Single(reduced, m => m.Content is { } c && c.Contains("古い画像"));
        Assert.Null(oldImageMsg.ImageDataUrls);
        Assert.Contains("［画像:", oldImageMsg.Content);

        var newImageMsg = Assert.Single(reduced, m => m.ImageDataUrls is { Count: > 0 });
        Assert.Equal(["data:image/png;base64,NEW1", "data:image/png;base64,NEW2"], newImageMsg.ImageDataUrls);
    }

    [Fact]
    public void 最新画像が3枚以上でも最大2枚に絞られる()
    {
        var messages = new List<LlmChatMessage>
        {
            new("system", "system"),
            new("user", "複数画像", ImageDataUrls: ["data:1", "data:2", "data:3"]),
        };

        var (reduced, _) = LocalFallbackPromptReducer.Reduce(messages, null);

        var imageMsg = Assert.Single(reduced, m => m.ImageDataUrls is { Count: > 0 });
        Assert.Equal(2, imageMsg.ImageDataUrls!.Count);
    }

    [Fact]
    public void 画像が無ければ従来どおりテキストのみで処理される()
    {
        var messages = new List<LlmChatMessage>
        {
            new("system", "system"),
            new("user", "画像なしの通常メッセージ"),
        };

        var (reduced, _) = LocalFallbackPromptReducer.Reduce(messages, null);

        Assert.DoesNotContain(reduced, m => m.ImageDataUrls is { Count: > 0 });
        Assert.DoesNotContain(reduced, m => m.Content is { } c && c.Contains("［画像:"));
    }

    [Fact]
    public void 台帳は固定位置でなく時系列の正位置へ挿入される()
    {
        var call = new LlmToolCall("call_1", "get_stock", "{}");
        var messages = new List<LlmChatMessage>
        {
            new("system", "system"),
            new("assistant", "OLD1"),
            new("assistant", "OLD2"),
            new("user", "起動文"),
            new("assistant", null, ToolCalls: [call]),
            new("tool", "result", ToolCallId: call.Id, ToolName: call.Name),
            new("assistant", "ナッジ"),
        };

        var (reduced, _) = LocalFallbackPromptReducer.Reduce(messages, null);

        var contents = reduced.Select(m => m.Content is { } c && c.StartsWith("[直近ツール実行]") ? "[直近ツール実行]" : m.Content).ToList();
        Assert.Equal(["OLD1", "OLD2", "起動文", "[直近ツール実行]", "ナッジ"], contents.Skip(1));
    }

    [Fact]
    public void 台帳の位置はペアより後の通常会話を巻き込まない_逆順ケース()
    {
        var call = new LlmToolCall("call_1", "get_stock", "{}");
        var messages = new List<LlmChatMessage>
        {
            new("system", "system"),
            new("assistant", null, ToolCalls: [call]),
            new("tool", "result", ToolCallId: call.Id, ToolName: call.Name),
            new("assistant", "OLD1"),
            new("user", "起動文"),
        };

        var (reduced, _) = LocalFallbackPromptReducer.Reduce(messages, null);

        var contents = reduced.Select(m => m.Content is { } c && c.StartsWith("[直近ツール実行]") ? "[直近ツール実行]" : m.Content).ToList();
        Assert.Equal(["[直近ツール実行]", "OLD1", "起動文"], contents.Skip(1));
    }

    [Fact]
    public void ツール未指定でも例外にならない()
    {
        var (_, tools) = LocalFallbackPromptReducer.Reduce([new("user", "hi")], null);
        Assert.Null(tools);
    }
}
