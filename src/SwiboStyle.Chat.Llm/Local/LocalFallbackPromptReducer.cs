namespace SwiboStyle.Chat.Llm;

/// <summary>プロセス内の小型モデル向けの一時的な縮約。小さいモデルは、他人の発言の続きを作る・同じ文を繰り返すなどの退化を起こしやすい。何も保存しない。</summary>
public static class LocalFallbackPromptReducer
{
    /// <summary>台帳に残すツール呼び出しの組の数。</summary>
    private const int PairKeepCount = 4;

    /// <summary>残す通常の会話の件数。</summary>
    private const int NormalMessageCap = 6;

    /// <summary>通常の会話 1 件の文字数の上限。</summary>
    private const int NormalMessageCharLimit = 300;

    /// <summary>元の system の先頭から残す骨子の文字数の上限。</summary>
    private const int CoreHeaderCharLimit = 200;

    /// <summary>ツールの説明の文字数の上限。</summary>
    private const int ToolDescriptionCharLimit = 80;

    /// <summary>台帳の引数の要約の文字数の上限。</summary>
    private const int LedgerArgsCharLimit = 60;

    /// <summary>台帳の結果の要約の文字数の上限。</summary>
    private const int LedgerResultCharLimit = 120;

    /// <summary>実データを残す画像の枚数（最新の画像つきメッセージだけ）。</summary>
    private const int MaxKeptImages = 2;

    /// <summary>呼び出しの直前に文脈を縮める。末尾の user のメッセージと最新の画像は全文を保つ。</summary>
    public static (IReadOnlyList<LlmChatMessage> Messages, IReadOnlyList<LlmToolSpec>? Tools) Reduce(
        IReadOnlyList<LlmChatMessage> messages, IReadOnlyList<LlmToolSpec>? tools, LocalFallbackPromptOptions? options = null)
    {
        var reducedTools = ReduceTools(tools);

        if (messages.Count == 0)
            return (messages, reducedTools);

        var latestImageIndex = LastIndexWhere(messages, m => m.ImageDataUrls is { Count: > 0 });
        var handled = HandleImages(messages, latestImageIndex);

        var originalSystem = handled[0].Role == "system" ? handled[0] : null;
        var (pairs, pairIndices, ledgerPosition) = ExtractToolPairs(handled, PairKeepCount);

        var triggerIndex = LastIndexWhere(handled, m => m.Role == "user");

        var keepFullIndices = new HashSet<int>();
        if (triggerIndex >= 0)
            keepFullIndices.Add(triggerIndex);
        if (latestImageIndex >= 0)
            keepFullIndices.Add(latestImageIndex);

        var candidateIndices = new List<int>();
        for (var i = 0; i < handled.Count; i++)
        {
            if (i == 0 && originalSystem is not null)
                continue;
            if (pairIndices.Contains(i))
                continue;
            candidateIndices.Add(i);
        }

        var oldCandidates = candidateIndices.Where(i => !keepFullIndices.Contains(i)).ToList();
        var cappedOld = oldCandidates.Count > NormalMessageCap
            ? oldCandidates.Skip(oldCandidates.Count - NormalMessageCap).ToList()
            : oldCandidates;

        var finalIndices = cappedOld.Concat(candidateIndices.Where(keepFullIndices.Contains)).Distinct().OrderBy(i => i);

        // 台帳は system の直後ではなく、時系列の位置に挿す（順序が逆転しないように）。
        var entries = new List<(int Index, LlmChatMessage Message)>();
        foreach (var i in finalIndices)
            entries.Add((i, keepFullIndices.Contains(i) ? handled[i] : TruncateContent(handled[i])));
        if (pairs.Count > 0 && ledgerPosition is int position)
            entries.Add((position, BuildLedgerMessage(pairs)));

        var result = new List<LlmChatMessage> { BuildLocalSystem(originalSystem?.Content, options ?? new LocalFallbackPromptOptions()) };
        result.AddRange(entries.OrderBy(e => e.Index).Select(e => e.Message));

        return (result, reducedTools);
    }

    private static IReadOnlyList<LlmToolSpec>? ReduceTools(IReadOnlyList<LlmToolSpec>? tools) =>
        tools?.Select(t => t with { Description = ShortenDescription(t.Description) }).ToList();

    private static string ShortenDescription(string description)
    {
        if (string.IsNullOrEmpty(description))
            return description;
        var periodIndex = description.IndexOf('。');
        var firstSentence = periodIndex >= 0 ? description[..(periodIndex + 1)] : description;
        return Truncate(firstSentence, ToolDescriptionCharLimit);
    }

    private static List<LlmChatMessage> HandleImages(IReadOnlyList<LlmChatMessage> messages, int latestImageIndex)
    {
        var result = new List<LlmChatMessage>(messages.Count);
        for (var i = 0; i < messages.Count; i++)
        {
            var m = messages[i];
            if (m.ImageDataUrls is not { Count: > 0 })
            {
                result.Add(m);
                continue;
            }
            if (i == latestImageIndex)
            {
                var kept = m.ImageDataUrls.Count > MaxKeptImages ? m.ImageDataUrls.Take(MaxKeptImages).ToList() : m.ImageDataUrls;
                result.Add(m with { ImageDataUrls = kept });
            }
            else
            {
                var caption = string.IsNullOrWhiteSpace(m.Content) ? "添付" : m.Content!.Trim();
                result.Add(m with { ImageDataUrls = null, Content = $"［画像: {caption}］" });
            }
        }
        return result;
    }

    /// <summary>
    /// 直近のツール呼び出しと結果を組にする。
    /// ID ではなく位置で対応づける。ラウンドごとに ID を振り直すモデルがあるため。
    /// </summary>
    private static (List<ToolPair> Pairs, HashSet<int> Indices, int? LedgerPosition) ExtractToolPairs(
        IReadOnlyList<LlmChatMessage> messages, int keep)
    {
        var all = new List<(ToolPair Pair, int AssistantIndex, int? ResultIndex)>();
        for (var i = 0; i < messages.Count; i++)
        {
            var m = messages[i];
            if (m.Role != "assistant" || m.ToolCalls is not { Count: > 0 })
                continue;

            var blockStart = i + 1;
            var blockEnd = blockStart;
            while (blockEnd < messages.Count && messages[blockEnd].Role == "tool")
                blockEnd++;

            var consumed = new bool[blockEnd - blockStart];
            var resultIndexByCall = new int?[m.ToolCalls.Count];

            for (var c = 0; c < m.ToolCalls.Count; c++)
            {
                var call = m.ToolCalls[c];
                for (var t = blockStart; t < blockEnd; t++)
                {
                    if (consumed[t - blockStart])
                        continue;
                    if (messages[t].ToolCallId == call.Id)
                    {
                        resultIndexByCall[c] = t;
                        consumed[t - blockStart] = true;
                        break;
                    }
                }
            }

            var cursor = blockStart;
            for (var c = 0; c < m.ToolCalls.Count; c++)
            {
                if (resultIndexByCall[c] is not null)
                    continue;
                while (cursor < blockEnd && consumed[cursor - blockStart])
                    cursor++;
                if (cursor >= blockEnd)
                    continue;
                resultIndexByCall[c] = cursor;
                consumed[cursor - blockStart] = true;
                cursor++;
            }

            for (var c = 0; c < m.ToolCalls.Count; c++)
            {
                var call = m.ToolCalls[c];
                var resultIndex = resultIndexByCall[c];
                var resultContent = resultIndex is int ri ? messages[ri].Content : null;
                all.Add((new ToolPair(call.Name, call.ArgumentsJson, resultContent), i, resultIndex));
            }
        }

        var indices = new HashSet<int>();
        foreach (var (_, assistantIndex, resultIndex) in all)
        {
            indices.Add(assistantIndex);
            if (resultIndex is int ri)
                indices.Add(ri);
        }

        var kept = all.Count > keep ? all.Skip(all.Count - keep).ToList() : all;
        var pairs = kept.Select(x => x.Pair).ToList();
        var ledgerPosition = kept.Count > 0 ? kept.Min(x => x.AssistantIndex) : (int?)null;
        return (pairs, indices, ledgerPosition);
    }

    private static LlmChatMessage BuildLedgerMessage(IReadOnlyList<ToolPair> pairs)
    {
        var body = new System.Text.StringBuilder("[直近ツール実行]");
        foreach (var p in pairs)
        {
            var args = Truncate((p.ArgumentsJson ?? "{}").ReplaceLineEndings(" "), LedgerArgsCharLimit);
            var resultText = Truncate(string.IsNullOrEmpty(p.Result) ? "(結果なし)" : p.Result.ReplaceLineEndings(" "), LedgerResultCharLimit);
            body.Append('\n').Append("- ").Append(p.Name).Append(' ').Append(args).Append(" => ").Append(resultText);
        }
        return new LlmChatMessage("system", body.ToString());
    }

    /// <summary>先頭の system の最初の段落と、固定の文面を合わせる。</summary>
    private static LlmChatMessage BuildLocalSystem(string? originalSystemContent, LocalFallbackPromptOptions options)
    {
        var header = ExtractCoreHeader(originalSystemContent);
        var sb = new System.Text.StringBuilder();
        if (header.Length > 0)
            sb.Append(header).Append("\n\n");
        sb.Append(options.SystemPrompt);
        if (options.ForbiddenInference.Length > 0)
            sb.Append('\n').Append('\n').Append(options.ForbiddenInference);
        return new LlmChatMessage("system", sb.ToString());
    }

    private static string ExtractCoreHeader(string? systemContent)
    {
        if (string.IsNullOrWhiteSpace(systemContent))
            return "";
        var normalized = systemContent.Replace("\r\n", "\n");
        var blankIndex = normalized.IndexOf("\n\n", StringComparison.Ordinal);
        var header = (blankIndex >= 0 ? normalized[..blankIndex] : normalized).Trim();
        return Truncate(header, CoreHeaderCharLimit);
    }

    private static LlmChatMessage TruncateContent(LlmChatMessage m) =>
        m.Content is { Length: > NormalMessageCharLimit }
            ? m with { Content = Truncate(m.Content, NormalMessageCharLimit) }
            : m;

    private static string Truncate(string s, int max) => s.Length <= max ? s : $"{s[..max]}…";

    private static int LastIndexWhere(IReadOnlyList<LlmChatMessage> list, Func<LlmChatMessage, bool> predicate)
    {
        for (var i = list.Count - 1; i >= 0; i--)
            if (predicate(list[i]))
                return i;
        return -1;
    }

    private readonly record struct ToolPair(string Name, string ArgumentsJson, string? Result);
}
