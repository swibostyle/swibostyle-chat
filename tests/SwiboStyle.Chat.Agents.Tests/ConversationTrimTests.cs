using SwiboStyle.Chat.Agents;
using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Agents.Tests;

public class ConversationTrimTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static LlmChatMessage System(string s) => new("system", s);
    private static LlmChatMessage User(string s) => new("user", s);
    private static LlmChatMessage AssistantCall(string id, string tool) => new("assistant", null, [new LlmToolCall(id, tool, "{}")]);
    private static LlmChatMessage ToolResult(string id, string tool, string body) => new("tool", body, ToolCallId: id, ToolName: tool);
    private static string Long(string head) => head + new string('。', 1200);
    private static ConversationTrim.TrimmedCall Call(string name, string? outcome = null) => new(name, outcome);

    [Fact]
    public void Drops_oldest_assistant_tool_exchange_as_one_unit()
    {
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            User("予約して"),
            AssistantCall("c1", "search_books"),
            ToolResult("c1", "search_books", "30冊"),
            AssistantCall("c2", "reserve_book"),
            ToolResult("c2", "reserve_book", "予約しました"),
        };

        var trimmed = ConversationTrim.TrimOldestExchange(messages);

        Assert.True(trimmed);
        Assert.Equal(
            ["system", "user", "assistant", "tool"],
            messages.Select(m => m.Role).ToList());
        Assert.Equal("reserve_book", messages[2].ToolCalls![0].Name);
    }

    [Fact]
    public void Removes_all_tool_results_following_one_assistant_call()
    {
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            User("様子は？"),
            AssistantCall("c1", "search_books"),
            ToolResult("c1", "search_books", "28冊"),
            ToolResult("c1b", "get_members", "60名"),
            AssistantCall("c2", "post_message"),
            ToolResult("c2", "post_message", "投稿しました"),
        };

        Assert.True(ConversationTrim.TrimOldestExchange(messages));

        for (var i = 0; i < messages.Count; i++)
            if (messages[i].Role == "tool")
                Assert.True(i > 0 && messages[i - 1].Role is "assistant" or "tool");
        Assert.DoesNotContain(messages, m => m.ToolCallId == "c1");
    }

    [Fact]
    public void Returns_false_when_only_system_and_trigger()
    {
        var messages = new List<LlmChatMessage> { System("役割"), User("こんにちは") };
        Assert.False(ConversationTrim.TrimOldestExchange(messages));
        Assert.Equal(2, messages.Count);
    }

    [Fact]
    public void Never_removes_the_leading_system_message()
    {
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            AssistantCall("c1", "x"),
            ToolResult("c1", "x", "r"),
        };
        Assert.True(ConversationTrim.TrimOldestExchange(messages));
        Assert.Equal("system", messages[0].Role);
        Assert.Single(messages);
    }

    [Fact]
    public void 畳んだ往復の名前を次に残るツール結果の先頭に注記として残す()
    {
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            User("全体まとめを"),
            AssistantCall("c1", "get_unread_mentions"),
            ToolResult("c1", "get_unread_mentions", Long("（連絡の束×5・長い）")),
            AssistantCall("c2", "search_books"),
            ToolResult("c2", "search_books", "30冊"),
        };

        Assert.True(ConversationTrim.TrimOldestExchange(messages, out var notice, new ConversationTrim.NoticeLedger()));

        Assert.NotNull(notice);
        Assert.Contains("get_unread_mentions", notice);
        Assert.Equal(["system", "user", "assistant", "tool"], messages.Select(m => m.Role).ToList());
        var lines = messages[3].Content!.Split('\n');
        Assert.Equal(notice, lines[0]);
        Assert.Equal("30冊", lines[^1]);
        Assert.Contains("呼び直せます", notice);
        Assert.DoesNotContain("このターン", notice);
        Assert.Contains("「完了」と記した記帳・操作は済んでいる", notice);
    }

    [Fact]
    public void 注記は次の縮約で往復ごと消えずに持ち越される()
    {
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            User("全体まとめを"),
            AssistantCall("c1", "get_unread_mentions"),
            ToolResult("c1", "get_unread_mentions", Long("長い")),
            AssistantCall("c2", "search_books"),
            ToolResult("c2", "search_books", Long("30冊")),
            AssistantCall("c3", "list_todos"),
            ToolResult("c3", "list_todos", "なし"),
        };

        var ledger = new ConversationTrim.NoticeLedger();
        Assert.True(ConversationTrim.TrimOldestExchange(messages, out var first, ledger));
        Assert.True(ConversationTrim.TrimOldestExchange(messages, out var second, ledger));

        Assert.Equal(["system", "user", "assistant", "tool"], messages.Select(m => m.Role).ToList());
        var lines = messages[3].Content!.Split('\n');
        Assert.Equal(first, lines[0]);
        Assert.Equal(second, lines[1]);
        Assert.Equal("なし", lines[2]);
        Assert.Contains("search_books", second);
    }

    [Fact]
    public void 畳んだ量より注記が長ければ注記を置かない()
    {
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            User("様子は？"),
            AssistantCall("c1", "list_todos"),
            ToolResult("c1", "list_todos", "なし"),
            AssistantCall("c2", "search_books"),
            ToolResult("c2", "search_books", "30冊"),
        };
        var before = messages.Sum(m => (m.Content?.Length ?? 0) + (m.ToolCalls?.Sum(c => c.Name.Length + c.ArgumentsJson.Length) ?? 0));

        Assert.True(ConversationTrim.TrimOldestExchange(messages, out var notice, new ConversationTrim.NoticeLedger()));

        Assert.Null(notice);
        Assert.Equal("30冊", messages[3].Content);
        var after = messages.Sum(m => (m.Content?.Length ?? 0) + (m.ToolCalls?.Sum(c => c.Name.Length + c.ArgumentsJson.Length) ?? 0));
        Assert.True(after < before);
    }

    [Fact]
    public void 完全な注記が収まらず短い注記なら収まるときは短い注記を置く()
    {
        var full = ConversationTrim.NoticeLine([Call("list_todos")]);
        var shorter = ConversationTrim.ShortNoticeLine([Call("list_todos")]);
        Assert.True(shorter.Length < full.Length);
        var room = ConversationTrim.NoticeTokens(shorter) + 5;
        Assert.Equal(shorter, ConversationTrim.Fit(room, full, shorter));
        Assert.Equal(full, ConversationTrim.Fit(ConversationTrim.NoticeTokens(full) + 1, full, shorter));
        Assert.Null(ConversationTrim.Fit(ConversationTrim.NoticeTokens(shorter), full, shorter));
        Assert.Null(ConversationTrim.Fit(0, full, shorter));

        var removedChars = room * ConversationTrim.RemovedCharsPerToken;
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            User("様子は？"),
            AssistantCall("c1", "list_todos"),
            ToolResult("c1", "list_todos", new string('a', removedChars - "list_todos".Length - 2)),
            AssistantCall("c2", "search_books"),
            ToolResult("c2", "search_books", "30冊"),
        };
        Assert.True(ConversationTrim.TrimOldestExchange(messages, out var notice, new ConversationTrim.NoticeLedger()));
        Assert.Equal(shorter, notice);
        Assert.StartsWith(shorter, messages[3].Content);
    }

    [Fact]
    public void 削った側はトークン効率のよい換算で少なく数え注記は1字1トークンで多く数える()
    {
        var shorter = ConversationTrim.ShortNoticeLine([Call("search_books")]);
        var asciiChars = shorter.Length * 2;
        Assert.True(ConversationTrim.RemovedTokens(asciiChars) < ConversationTrim.NoticeTokens(shorter));
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            User("様子は？"),
            AssistantCall("c1", "search_books"),
            ToolResult("c1", "search_books", new string('x', asciiChars - "search_books".Length - 2)),
            AssistantCall("c2", "list_todos"),
            ToolResult("c2", "list_todos", "なし"),
        };
        Assert.True(ConversationTrim.TrimOldestExchange(messages, out var notice, new ConversationTrim.NoticeLedger()));
        Assert.Null(notice);
        Assert.Equal("なし", messages[3].Content);
    }

    [Fact]
    public void 注記は結果の区分を添え完了だけを済んでいると言う()
    {
        var stampOk = ToolResultStamp.Append(Long("登録しました"), "write_record", 1, Now, ToolStatus.Ok);
        var stampSkipped = ToolResultStamp.Append("貸出中です", "reserve_book", 1, Now, ToolStatus.Skipped);
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            User("様子は？"),
            new("assistant", null, [new LlmToolCall("c1", "write_record", "{}"), new LlmToolCall("c2", "reserve_book", "{}"), new LlmToolCall("c3", "search_books", "{}")]),
            ToolResult("c1", "write_record", stampOk),
            ToolResult("c2", "reserve_book", stampSkipped),
            ToolResult("c3", "search_books", "30冊"),
            AssistantCall("c4", "list_todos"),
            ToolResult("c4", "list_todos", "なし"),
        };

        Assert.True(ConversationTrim.TrimOldestExchange(messages, out var notice, new ConversationTrim.NoticeLedger()));

        Assert.NotNull(notice);
        Assert.Contains("write_record（完了）", notice);
        Assert.Contains("reserve_book（未実行）", notice);
        Assert.Contains("・search_books ", notice);
        Assert.Contains("「完了」と記した記帳・操作は済んでいる", notice);
        Assert.Contains("未実行・エラー・区分の無いものは", notice);
    }

    [Fact]
    public void 撤回は注記行だけを外し注記だけのuser行は行ごと消す()
    {
        var ledger = new ConversationTrim.NoticeLedger();
        var trigger = User(ConversationTrim.NoticePrefix + " で始まる本物の起動文");
        var genuine = ConversationTrim.NoticePrefix + " という字句で始まるが台帳に無い本物の結果行";
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            trigger,
            AssistantCall("c1", "get_unread_mentions"),
            ToolResult("c1", "get_unread_mentions", Long("長い")),
            AssistantCall("c3", "list_todos"),
            ToolResult("c3", "list_todos", "なし"),
            AssistantCall("c4", "run_js"),
            ToolResult("c4", "run_js", genuine + "\n42"),
        };
        Assert.True(ConversationTrim.TrimOldestExchange(messages, out var n1, ledger));
        Assert.NotNull(n1);
        Assert.Equal(n1 + "\nなし", messages[3].Content);
        Assert.True(ConversationTrim.HasNotices(messages, ledger));

        var removed = ConversationTrim.RemoveNotices(messages, ledger);

        Assert.Equal(1, removed);
        Assert.Equal(["system", "user", "assistant", "tool", "assistant", "tool"], messages.Select(m => m.Role).ToList());
        Assert.Same(trigger, messages[1]);
        Assert.Equal("なし", messages[3].Content);
        Assert.Equal("c3", messages[3].ToolCallId);
        Assert.Equal(genuine + "\n42", messages[5].Content);
        Assert.False(ConversationTrim.HasNotices(messages, ledger));
        Assert.Equal(0, ConversationTrim.RemoveNotices(messages, ledger));
    }

    [Fact]
    public void 注記だけのuser行は撤回で行ごと消える()
    {
        var ledger = new ConversationTrim.NoticeLedger();
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            User("様子は？"),
            AssistantCall("c1", "search_books"),
            ToolResult("c1", "search_books", Long("30冊")),
        };
        Assert.True(ConversationTrim.TrimOldestExchange(messages, out var notice, ledger));
        Assert.Equal(notice, messages[^1].Content);

        Assert.Equal(1, ConversationTrim.RemoveNotices(messages, ledger));
        Assert.Equal(["system", "user"], messages.Select(m => m.Role).ToList());
    }

    [Fact]
    public void 注記と同じ文面の写しは注記と見なさない()
    {
        var ledger = new ConversationTrim.NoticeLedger();
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            User("様子は？"),
            AssistantCall("c1", "get_unread_mentions"),
            ToolResult("c1", "get_unread_mentions", Long("長い")),
            AssistantCall("c2", "search_books"),
            ToolResult("c2", "search_books", "30冊"),
        };
        Assert.True(ConversationTrim.TrimOldestExchange(messages, out var notice, ledger));
        Assert.NotNull(notice);

        var pasted = User(notice!);
        messages.Add(pasted);
        messages.Add(AssistantCall("c5", "run_js"));
        messages.Add(ToolResult("c5", "run_js", notice + "\n1"));

        var removed = ConversationTrim.RemoveNotices(messages, ledger);

        Assert.Equal(1, removed);
        Assert.Equal("30冊", messages[3].Content);
        Assert.Contains(pasted, messages);
        Assert.Equal(notice + "\n1", messages[^1].Content);
        Assert.False(ConversationTrim.HasNotices(messages, ledger));
    }

    [Fact]
    public void 写しは次の縮約で持ち越されない()
    {
        var ledger = new ConversationTrim.NoticeLedger();
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            User("様子は？"),
            AssistantCall("c1", "get_unread_mentions"),
            ToolResult("c1", "get_unread_mentions", Long("長い")),
            AssistantCall("c2", "search_books"),
            ToolResult("c2", "search_books", "30冊"),
        };
        Assert.True(ConversationTrim.TrimOldestExchange(messages, out var notice, ledger));
        messages.Insert(2, AssistantCall("c0", "run_js"));
        messages.Insert(3, ToolResult("c0", "run_js", notice + "\n" + Long("x")));

        Assert.True(ConversationTrim.TrimOldestExchange(messages, out _, ledger, allowNotice: true));

        var c2 = messages.Single(m => m.ToolCallId == "c2");
        Assert.Equal(1, c2.Content!.Split('\n').Count(l => l == notice));
    }

    [Fact]
    public void 台帳が空なら標識で始まる本文があっても撤回は何もしない()
    {
        var ledger = new ConversationTrim.NoticeLedger();
        var messages = new List<LlmChatMessage> { System("役割"), User(ConversationTrim.NoticePrefix + " 本物") };
        Assert.False(ConversationTrim.HasNotices(messages, ledger));
        Assert.Equal(0, ConversationTrim.RemoveNotices(messages, ledger));
        Assert.Equal(2, messages.Count);
    }

    [Fact]
    public void 撤回後の縮約は注記を置かない()
    {
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            User("様子は？"),
            AssistantCall("c1", "get_unread_mentions"),
            ToolResult("c1", "get_unread_mentions", Long("長い")),
            AssistantCall("c2", "search_books"),
            ToolResult("c2", "search_books", "30冊"),
        };
        Assert.True(ConversationTrim.TrimOldestExchange(messages, out var notice, new ConversationTrim.NoticeLedger(), allowNotice: false));
        Assert.Null(notice);
        Assert.Equal("30冊", messages[3].Content);
    }

    [Theory]
    [InlineData("本文\n（完了・このターンで 2 回目の noop・12:00:00）", "完了")]
    [InlineData("本文\n（完了・注意・このターンで 1 回目の attach・12:00:00）", "完了・注意")]
    [InlineData("本文\n（エラー・このターンで 1 回目の x・12:00:00）", "エラー")]
    [InlineData("本文\n（このターンで 1 回目の x・12:00:00）", null)]
    [InlineData("刻印なしの本文", null)]
    [InlineData("", null)]
    public void 結果の刻印から区分を読む(string content, string? expected)
    {
        Assert.Equal(expected, ConversationTrim.OutcomeLabel(content));
    }

    [Fact]
    public void 注記の持ち越しぶんも余地から引く()
    {
        var ledger = new ConversationTrim.NoticeLedger();
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            User("様子は？"),
            AssistantCall("c1", "get_unread_mentions"),
            ToolResult("c1", "get_unread_mentions", Long("長い")),
            AssistantCall("c2", "search_books"),
            ToolResult("c2", "search_books", "30冊"),
            AssistantCall("c3", "list_todos"),
            ToolResult("c3", "list_todos", "なし"),
        };
        Assert.True(ConversationTrim.TrimOldestExchange(messages, out var first, ledger));
        Assert.NotNull(first);
        Assert.Equal(first + "\n30冊", messages[3].Content);
        Assert.True(ConversationTrim.TrimOldestExchange(messages, out var second, ledger));
        Assert.Null(second);
        Assert.Equal(first + "\nなし", messages[3].Content);
    }

    [Fact]
    public void 後続の往復が無ければ注記は末尾のuser行に載る()
    {
        var trigger = User("様子は？");
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            trigger,
            AssistantCall("c1", "search_books"),
            ToolResult("c1", "search_books", Long("30冊")),
        };

        Assert.True(ConversationTrim.TrimOldestExchange(messages, out var notice, new ConversationTrim.NoticeLedger()));

        Assert.Equal(["system", "user", "user"], messages.Select(m => m.Role).ToList());
        Assert.Same(trigger, messages[1]);
        Assert.Equal(notice, messages[2].Content);
    }

    [Fact]
    public void Never_removes_a_user_message()
    {
        var trigger = User("@clerk 様子どう？");
        var messages = new List<LlmChatMessage>
        {
            System("役割"),
            AssistantCall("old", "x"),
            ToolResult("old", "x", "r"),
            trigger,
            AssistantCall("new", "y"),
            ToolResult("new", "y", "r"),
        };

        while (ConversationTrim.TrimOldestExchange(messages))
            Assert.Contains(messages, m => ReferenceEquals(m, trigger));

        Assert.Contains(messages, m => ReferenceEquals(m, trigger));
        Assert.DoesNotContain(messages, m => m.Role == "tool");
    }
}
