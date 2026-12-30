using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Agents;

/// <summary>
/// 文脈が収まらないときに、会話を一段階だけ縮める。最も古い道具の往復（呼び出しと結果）を丸ごと落とし、
/// 落としたことを一行の注記で残す。system と user の行は落とさない。
/// </summary>
public static class ConversationTrim
{
    /// <summary>注記の行頭の標識（読むための印で、判定には使わない）。</summary>
    public const string NoticePrefix = "［文脈超過］";

    /// <summary>置いた注記の台帳。注記と同じ文面の写しを取り違えないように、置いた場所（行の参照）で覚える。</summary>
    public sealed class NoticeLedger
    {
        private readonly Dictionary<LlmChatMessage, int> _carriers = new(ReferenceEqualityComparer.Instance);

        internal void Register(LlmChatMessage carrier, int lines) =>
            _carriers[carrier] = _carriers.GetValueOrDefault(carrier) + lines;

        internal int LeadingLines(LlmChatMessage m) => _carriers.GetValueOrDefault(m);

        internal int Forget(LlmChatMessage m) => _carriers.Remove(m, out var n) ? n : 0;

        /// <summary>置いてある注記の行数。</summary>
        public int Count => _carriers.Values.Sum();
    }

    internal const int NamesChars = 120;

    internal const int RemovedCharsPerToken = 4;

    /// <summary>最も古い往復を落とす。落とすものが無ければ false。</summary>
    public static bool TrimOldestExchange(List<LlmChatMessage> messages) => TrimOldestExchange(messages, out _, new NoticeLedger());

    /// <summary>最も古い往復を落とし、置いた注記を返す。</summary>
    public static bool TrimOldestExchange(List<LlmChatMessage> messages, out string? notice, NoticeLedger ledger) =>
        TrimOldestExchange(messages, out notice, ledger, allowNotice: true);

    /// <summary>
    /// 最も古い往復を落とす。allowNotice が false なら注記を置かない。
    /// 注記は、落とした量より短いと見積もれるときだけ置く。
    /// </summary>
    public static bool TrimOldestExchange(List<LlmChatMessage> messages, out string? notice, NoticeLedger ledger, bool allowNotice)
    {
        notice = null;
        for (var i = 1; i < messages.Count; i++)
        {
            if (!IsAssistantToolCall(messages[i]))
                continue;
            var end = i + 1;
            while (end < messages.Count && messages[end].Role == "tool")
                end++;
            var carried = new List<string>();
            var removedChars = 0;
            var outcomes = new Dictionary<string, string?>(StringComparer.Ordinal);
            for (var k = i; k < end; k++)
            {
                removedChars += CharsOf(messages[k]);
                if (k > i)
                {
                    carried.AddRange(LeadingNotices(messages[k], ledger));
                    if (messages[k].ToolCallId is string id)
                        outcomes[id] = OutcomeLabel(messages[k].Content);
                }
            }
            var calls = messages[i].ToolCalls!
                .Where(c => !string.IsNullOrEmpty(c.Name))
                .Select(c => new TrimmedCall(c.Name, outcomes.GetValueOrDefault(c.Id)))
                .Distinct().ToList();
            for (var k = i + 1; k < end; k++)
                ledger.Forget(messages[k]);
            messages.RemoveRange(i, end - i);
            if (!allowNotice)
                return true;
            // 上限はトークンなので、落とした側は少なく、注記は多く見積もる。
            var room = RemovedTokens(removedChars) - carried.Sum(c => NoticeTokens(c) + 1);
            notice = Fit(room, NoticeLine(calls), ShortNoticeLine(calls));
            if (notice is not null)
                carried.Add(notice);
            if (carried.Count > 0)
                Place(messages, i, carried, ledger);
            return true;
        }
        return false;
    }

    /// <summary>落とした呼び出しの名前と、結果の区分。</summary>
    public readonly record struct TrimmedCall(string Name, string? Outcome)
    {
        /// <inheritdoc/>
        public override string ToString() => Outcome is null ? Name : $"{Name}（{Outcome}）";
    }

    /// <summary>注記の文。</summary>
    public static string NoticeLine(IReadOnlyList<TrimmedCall> calls) =>
        $"{NoticePrefix}{Names(calls)} の往復（呼び出しと結果）は、文脈が収まらなかったため畳まれ、いまは見えていません。"
        + "読み取りの結果が要るなら呼び直せます。「完了」と記した記帳・操作は済んでいるので繰り返しません。"
        + "未実行・エラー・区分の無いものは、必要なら結果を確かめてから改めて呼べます。";

    /// <summary>短い注記の文。</summary>
    public static string ShortNoticeLine(IReadOnlyList<TrimmedCall> calls) =>
        $"{NoticePrefix}{Names(calls)} の往復を畳みました（結果は見えません）。";

    private static string Names(IReadOnlyList<TrimmedCall> calls) =>
        calls.Count == 0 ? "ツール" : TextUtil.Truncate(string.Join("・", calls.Select(c => c.ToString())), NamesChars);

    internal static string? Fit(int room, string full, string shorter) =>
        NoticeTokens(full) < room ? full : NoticeTokens(shorter) < room ? shorter : null;

    internal static int RemovedTokens(int chars) => chars / RemovedCharsPerToken;

    internal static int NoticeTokens(string notice) => notice.Length;

    internal static string? OutcomeLabel(string? content)
    {
        if (string.IsNullOrEmpty(content))
            return null;
        var nl = content.LastIndexOf('\n');
        var last = (nl < 0 ? content : content[(nl + 1)..]).Trim();
        if (!last.StartsWith('（') || !last.EndsWith('）') || !last.Contains("このターンで"))
            return null;
        var head = last[1..last.IndexOf("このターンで", StringComparison.Ordinal)];
        if (!head.EndsWith('・'))
            return null;
        var label = head[..^1];
        return label.Length == 0 ? null : label;
    }

    private static int CharsOf(LlmChatMessage m)
    {
        var n = (m.Content?.Length ?? 0) + (m.Reasoning?.Length ?? 0);
        if (m.ToolCalls is { } calls)
            foreach (var c in calls)
                n += (c.Name?.Length ?? 0) + (c.ArgumentsJson?.Length ?? 0);
        return n;
    }

    /// <summary>台帳の注記が会話に残っているか。</summary>
    public static bool HasNotices(IReadOnlyList<LlmChatMessage> messages, NoticeLedger ledger)
    {
        if (ledger.Count == 0)
            return false;
        foreach (var m in messages)
            if (ledger.LeadingLines(m) > 0)
                return true;
        return false;
    }

    /// <summary>台帳の注記を会話から外し、外した行数を返す（注記を置いてもなお収まらないときに使う）。</summary>
    public static int RemoveNotices(List<LlmChatMessage> messages, NoticeLedger ledger)
    {
        if (ledger.Count == 0)
            return 0;
        var removed = 0;
        for (var j = messages.Count - 1; j >= 0; j--)
        {
            var m = messages[j];
            var hit = ledger.Forget(m);
            if (hit == 0 || m.Content is not string content)
                continue;
            var lines = content.Split('\n');
            hit = Math.Min(hit, lines.Length);
            var kept = lines[hit..];
            removed += hit;
            if (kept.Length == 0 && m.Role == "user")
            {
                messages.RemoveAt(j);
                continue;
            }
            messages[j] = m with { Content = string.Join("\n", kept) };
        }
        return removed;
    }

    private static void Place(List<LlmChatMessage> messages, int from, List<string> notices, NoticeLedger ledger)
    {
        var block = string.Join("\n", notices);
        var lines = block.Split('\n').Length;
        for (var j = from; j < messages.Count; j++)
        {
            if (messages[j].Role != "tool")
                continue;
            var body = messages[j].Content ?? "";
            var previous = ledger.Forget(messages[j]);
            messages[j] = messages[j] with { Content = body.Length == 0 ? block : block + "\n" + body };
            ledger.Register(messages[j], lines + previous);
            return;
        }
        var carrier = new LlmChatMessage("user", block);
        messages.Add(carrier);
        ledger.Register(carrier, lines);
    }

    private static IEnumerable<string> LeadingNotices(LlmChatMessage m, NoticeLedger ledger)
    {
        var n = ledger.LeadingLines(m);
        if (n == 0 || string.IsNullOrEmpty(m.Content))
            return [];
        return m.Content.Split('\n').Take(n);
    }

    private static bool IsAssistantToolCall(LlmChatMessage m) =>
        m.Role == "assistant" && m.ToolCalls is { Count: > 0 };
}
