using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Agents;

/// <summary>検閲した範囲1つ分の、道具の結果として記録するフィードバック。<paramref name="ArgsJson"/> は、読めた引数か <c>{}</c>。</summary>
public sealed record CensorFeedback(string Name, string ArgsJson, string ResultText, ToolStatus Status);

/// <summary>
/// 本文に書かれた呼び出しの扱いの計画。先頭・末尾にある提示中の道具の呼び出しは実行し（<c>EdgeCalls</c>）、
/// ほかは実行せずにフィードバックを返す。道具名の無い引数の JSON と、判定器が呼び出しと読んだ塊は、
/// 別に本文を残す（<c>NamelessArgs</c>・<c>JudgedArgs</c> は4件まで、総数は <c>NamelessCount</c>・<c>JudgedCount</c>）。
/// <c>FencedBody</c> は範囲を検閲のフェンス（<see cref="CensoredFence"/>）に置き換えた本文、<c>ProseOnly</c> はその散文。
/// </summary>
public sealed record CensorPlan(
    string FencedBody,
    string ProseOnly,
    IReadOnlyList<LlmToolCall> EdgeCalls,
    IReadOnlyList<CensorFeedback> Feedback,
    int SpanCount,
    IReadOnlyList<string> NamelessArgs,
    int SealedCount,
    int QuotedUnsealedCount,
    int NamelessCount,
    IReadOnlyList<CensorSpan> Spans,
    IReadOnlyList<(string Fragment, string? ToolName)> JudgedArgs,
    int JudgedCount,
    int NamelessSealedCount)
{
    /// <summary>実行する呼び出しの上限。超えたら、全部実行しない。</summary>
    private const int MaxEdgeCalls = 4;

    /// <summary>フィードバックの件数の上限。</summary>
    private const int MaxFeedback = 4;

    /// <summary>
    /// 上限に収める。引数まで読めた呼び出しを先に残し、溢れた件数は最後の通知に添える。
    /// </summary>
    private static IReadOnlyList<CensorFeedback> CapFeedback(List<CensorFeedback> feedback, HashSet<CensorFeedback> callFeedback)
    {
        var ordered = feedback.Where(callFeedback.Contains).Concat(feedback.Where(f => !callFeedback.Contains(f))).ToList();
        if (ordered.Count <= MaxFeedback)
            return ordered;
        var kept = ordered.Take(MaxFeedback).ToList();
        var dropped = ordered.Count - MaxFeedback;
        var last = kept[^1];
        kept[^1] = last with { ResultText = last.ResultText + $"（ほかに {dropped} 件、本文に書かれたツール呼び出しを実行していません。）" };
        return kept;
    }

    /// <summary>引数の JSON のキーの集合。読めなければ空。</summary>
    private static HashSet<string> ArgKeys(string argsJson)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(argsJson);
            if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
                foreach (var prop in doc.RootElement.EnumerateObject())
                    keys.Add(prop.Name);
        }
        catch (System.Text.Json.JsonException)
        {
        }
        return keys;
    }

    /// <summary>失敗した実行の標識。</summary>
    public static readonly string FailedLabel = $"{ToolStatusText.Label(ToolStatus.Error)}・{ToolStatusText.Label(ToolStatus.Skipped)}";

    /// <summary>実行しない場合の逃げ道の案内（道具の呼び出しを必須にした追いの往復でも、出口を残す）。</summary>
    public const string NoopEscape = "実行しないなら noop を呼んでください（reason にその旨を添えて）。";

    /// <summary>引用や例示だった場合の逃げ道の案内。</summary>
    public const string QuoteEscape = "引用・例示として書いただけなら、noop を呼んで（reason にその旨を添えて）このターンを閉じてください。";

    /// <summary>
    /// 本文を走査して計画を立てる。範囲が無ければ null。<paramref name="registeredNames"/> は分類に使う道具名、
    /// <paramref name="presentedNames"/> は実行を許す道具名、<paramref name="endStates"/> は失敗の通知に添える状態の文、
    /// <paramref name="argShapes"/> は道具の引数の形。<paramref name="judged"/> は、1回目の計画の残りを判定器に掛けて、
    /// 呼び出しと読んだ区間（2回目の計画で渡す）。
    /// </summary>
    public static CensorPlan? Build(string answer, IReadOnlyList<string> registeredNames, IReadOnlySet<string> presentedNames, ToolEndStates endStates,
        IReadOnlyList<ToolArgShape>? argShapes = null, IReadOnlyList<ToolCallText.JudgedSpan>? judged = null)
    {
        var spans = ToolCallText.ScanForCensor(answer, registeredNames, argShapes, judged);
        if (spans.Count == 0)
            return null;
        var text = answer.ReplaceLineEndings("\n");
        var knownNames = new HashSet<string>(registeredNames, ToolNameMatch.Comparer);

        var edgeSpans = new List<(int SpanIndex, IReadOnlyList<LlmToolCall> Calls)>();
        var feedback = new List<CensorFeedback>();
        var callFeedback = new HashSet<CensorFeedback>(ReferenceEqualityComparer.Instance);
        void AddCallFeedback(CensorFeedback f)
        {
            feedback.Add(f);
            callFeedback.Add(f);
        }
        var nameless = new List<string>();
        var judgedArgs = new List<(string, string?)>();
        var exec = new FenceExec[spans.Count];
        // 先頭・末尾の位置の判定では、道具名の無い引数、判定器の区間、散文を含みうる範囲、引数の読めない範囲を
        // 散文として扱う（隣の途中の呼び出しが、端の呼び出しに昇格して実行されないようにする）。
        var positional = spans.Where(s => s.Kind is not (CensorSpanKind.ArgsOnlyJson or CensorSpanKind.JudgedCall)
            && !s.CoversProse && !s.ArgsBroken).ToList();
        for (var i = 0; i < spans.Count; i++)
        {
            var s = spans[i];
            // 名前は推測なので、道具の往復には載せない。
            if (s.Kind == CensorSpanKind.JudgedCall)
            {
                judgedArgs.Add((text[s.Start..s.End].Trim(), s.AttemptedName));
                exec[i] = FenceExec.Skipped;
                continue;
            }
            // 名前が無いので、実行も封印もしない。偽の名前の往復は、正しい書き方の手本に見えるので作らない。
            if (s.Kind == CensorSpanKind.ArgsOnlyJson)
            {
                nameless.Add(text[s.Start..s.End].Trim());
                exec[i] = FenceExec.Skipped;
                continue;
            }
            if (s.Calls is { Count: > 0 } calls)
            {
                var presented = calls.All(c => presentedNames.Contains(c.Name));
                var atEdge = ToolCallText.SpanAtHead(text, positional, s) || ToolCallText.SpanAtTail(text, positional, s);
                // フェンスに入れた呼び出しは、引数の形と、JSON の厳密さも確かめる。
                var fencedJson = s.InDocFence && s.ExecutableInPlace;
                var shapeOk = !fencedJson || calls.All(c => ToolArgShapes.Fits(argShapes, ToolNameMatch.Canonical(knownNames, c.Name), ArgKeys(c.ArgumentsJson)));
                var strictOk = !fencedJson || ToolCallText.IsStrictJsonEnvelope(registeredNames,
                    s.Kind == CensorSpanKind.FencedEnvelope ? ToolCallText.FenceInner(text[s.Start..s.End]) : text[s.Start..s.End]);
                if (presented && atEdge && s.ExecutableInPlace && shapeOk && strictOk)
                {
                    edgeSpans.Add((i, calls));
                    exec[i] = FenceExec.Ok;
                    continue;
                }
                // 実行するつもりの呼び出しは、失敗として強く伝え、「まだ起きていない」状態を名乗る。
                // 弱い一般文だと、モデルは実行済みとして先へ進む。理由は、根本のものから選ぶ。
                if (presented && (!s.InlineCode || s.InlineAlone))
                {
                    var why = s.InlineAlone
                        ? "バッククオートで囲まれていたため（バッククオートの中のツール呼び出しは実行されません）"
                        : s.InDocFence && !s.ExecutableInPlace
                        ? "文書例のフェンス（言語タグ付き）か引用タグの中に書かれていたため"
                        : !strictOk
                            ? "```json の中身が厳密な JSON エンベロープでないため（緩い書き方・arguments がオブジェクトでない）"
                        : !shapeOk
                            ? "引数が形に合わないため（" + string.Join("／", calls.Select(c =>
                                ToolArgShapes.Signature(argShapes, ToolNameMatch.Canonical(knownNames, c.Name)) is { } sig ? $"{c.Name} の引数の並び: {sig}" : c.Name)) + "）"
                            : "本文の途中に書かれていたため（実行に回るのは先頭か末尾に置かれたものだけ）";
                    foreach (var c in calls)
                        AddCallFeedback(new CensorFeedback(c.Name, c.ArgumentsJson,
                            $"【{FailedLabel}】{c.Name} は実行されませんでした（{why}）。{endStates.Describe(c.Name)}。"
                            + $"実行するなら tool_calls で {c.Name} を呼び出してください（引数は保存済みなのでそのまま渡せます）。"
                            + NoopEscape,
                            ToolStatus.Error));
                    exec[i] = FenceExec.Error;
                    continue;
                }
                // 引用は押し付けずに、「この呼び出しは実行していない」という事実を先に置く。
                foreach (var c in calls)
                    AddCallFeedback(new CensorFeedback(c.Name, c.ArgumentsJson,
                        $"【{ToolStatusText.Label(ToolStatus.Skipped)}】この {c.Name} は実行していません（本文に書かれたツール呼び出しは実行されません）。"
                        + "実行が必要なら tool_calls で呼び出してください（引数は保存済みなのでそのまま渡せます）。"
                        + QuoteEscape,
                        ToolStatus.Skipped));
                exec[i] = FenceExec.Skipped;
            }
            else if (s.Kind == CensorSpanKind.HeadingCall && s.AttemptedName is { Length: > 0 } headingName)
            {
                feedback.Add(new CensorFeedback(headingName, "{}",
                    $"【{ToolStatusText.Label(ToolStatus.Skipped)}】この {headingName} は実行していません（見出しに書かれたツール名は実行されません）。"
                    + "実行が必要なら tool_calls で引数つきに呼び出してください。" + NoopEscape,
                    ToolStatus.Skipped));
                exec[i] = FenceExec.Skipped;
            }
            else if (s.AttemptedName is { Length: > 0 } name)
            {
                if (s.ArgsBroken)
                {
                    feedback.Add(new CensorFeedback(name, "{}",
                        "引数が JSON として読めなかったため実行していません。実行するなら tool_calls で正しい引数を渡してください。" + NoopEscape,
                        ToolStatus.Error));
                    exec[i] = FenceExec.Error;
                }
                // 知っている名前に「存在しません」とは言わない。黙って落とすと、実行されていないことが伝わらない。
                else if (knownNames.Contains(name))
                {
                    var sigHint = ToolArgShapes.Signature(argShapes, ToolNameMatch.Canonical(knownNames, name)) is { } sig
                        ? $"引数の並び: {sig}。" : "";
                    feedback.Add(new CensorFeedback(name, "{}",
                        $"【{ToolStatusText.Label(ToolStatus.Skipped)}】この {name} は実行していません（本文に書かれた記述で、引数が読み取れないか形に合いません）。"
                        + $"{sigHint}実行が必要なら tool_calls で引数つきに呼び出してください。"
                        + QuoteEscape,
                        ToolStatus.Skipped));
                    exec[i] = FenceExec.Skipped;
                }
                else
                {
                    // 綴りの近い名前は提示するだけで、実行しない。
                    var suggestions = ToolNameMatch.Suggest(registeredNames, name);
                    var hint = suggestions.Count == 0
                        ? ""
                        : "もしかして：" + string.Join("／", suggestions.Select(sg =>
                            ToolArgShapes.Signature(argShapes, sg.Name) is { } sig ? $"{sg.Name}（引数: {sig}）" : sg.Name)) + "。";
                    feedback.Add(new CensorFeedback(name, "{}",
                        $"{name} というツールは存在しません（本文に書かれた呼び出しは実行されていません）。{hint}"
                        + "実行するなら tool_calls で実在のツールを呼んでください。" + NoopEscape,
                        ToolStatus.Error));
                    exec[i] = FenceExec.Error;
                }
            }
            else
            {
                exec[i] = FenceExec.Skipped;
            }
        }

        // 多すぎれば全部実行せず、理由と引数を知らせる。
        var edgeCalls = new List<LlmToolCall>();
        if (edgeSpans.Sum(e => e.Calls.Count) > MaxEdgeCalls)
        {
            foreach (var (spanIndex, calls) in edgeSpans)
            {
                exec[spanIndex] = FenceExec.Skipped;
                foreach (var c in calls)
                    AddCallFeedback(new CensorFeedback(c.Name, c.ArgumentsJson,
                        $"【{ToolStatusText.Label(ToolStatus.Skipped)}】この {c.Name} は実行していません"
                        + "（1つの本文に書かれた呼び出しが多すぎるため＝縮退の疑い）。"
                        + "実行が必要なら tool_calls で1つずつ呼び出してください（引数は保存済み）。" + NoopEscape,
                        ToolStatus.Skipped));
            }
        }
        else
        {
            foreach (var (_, calls) in edgeSpans)
                edgeCalls.AddRange(calls);
        }
        for (var i = 0; i < edgeCalls.Count; i++)
            edgeCalls[i] = edgeCalls[i] with { Id = $"text_{i}" };

        // 実行するものは必ず封印する。ほかは、文中のバッククオートの引用だけを残す。
        // 道具名の無い引数の JSON は、フェンスに入っていれば封印し、裸なら残す。
        var seal = new bool[spans.Count];
        var sealedCount = 0;
        var quotedUnsealed = 0;
        var namelessSealed = 0;
        for (var i = 0; i < spans.Count; i++)
        {
            if (spans[i].Kind == CensorSpanKind.ArgsOnlyJson)
            {
                seal[i] = spans[i].FenceInfo is not null && !spans[i].InlineCode;
                if (seal[i])
                {
                    sealedCount++;
                    namelessSealed++;
                }
                continue;
            }
            seal[i] = exec[i] == FenceExec.Ok || !spans[i].SealExempt;
            if (seal[i])
                sealedCount++;
            else
                quotedUnsealed++;
        }

        // 重なりがあっても落ちないようにする。
        var sb = new System.Text.StringBuilder();
        var pos = 0;
        for (var i = 0; i < spans.Count; i++)
        {
            if (!seal[i])
                continue;
            var spanStart = Math.Max(pos, spans[i].Start);
            var spanEnd = Math.Max(spanStart, spans[i].End);
            sb.Append(text, pos, spanStart - pos);
            sb.Append(CensoredFence.Wrap(text[spanStart..spanEnd], exec[i]));
            pos = spanEnd;
        }
        sb.Append(text, pos, text.Length - pos);
        var fenced = sb.ToString();

        return new CensorPlan(fenced, CensoredFence.RemoveForModel(fenced), edgeCalls,
            CapFeedback(feedback, callFeedback), spans.Count, nameless.Take(MaxFeedback).ToList(), sealedCount, quotedUnsealed,
            nameless.Count, spans, judgedArgs.Take(MaxFeedback).ToList(), judgedArgs.Count, namelessSealed);
    }
}

