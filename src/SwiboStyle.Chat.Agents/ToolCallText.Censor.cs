using System.Text.Json;
using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Agents;

/// <summary>検閲する範囲の形の種別。</summary>
public enum CensorSpanKind
{
    /// <summary><c>&lt;tool_call(s)&gt;</c> などのタグの塊。</summary>
    TagBlock,

    /// <summary>``` フェンスに包まれた呼び出しの JSON。</summary>
    FencedEnvelope,

    /// <summary>呼び出しの体裁を備えた JSON（波括弧で囲まない <c>tool_calls: [ … ]</c> を含む）。</summary>
    Envelope,

    /// <summary>自己終了タグや、道具名を要素名にしたタグ。</summary>
    SelfClosingTag,

    /// <summary>既知の道具名の呼び出しの形（<c>NAME {…}</c>／<c>NAME(…)</c>）。</summary>
    NamedCall,

    /// <summary>Markdown の見出しに置いた道具名。引数は拾わず、実行しない。</summary>
    HeadingCall,

    /// <summary>末尾の <c>{…}</c> のあとに道具名を置いた形。</summary>
    TailMirror,

    /// <summary>制御トークンなどの標識（終端が決まらないので行末まで）。</summary>
    Marker,

    /// <summary>判定器（<see cref="ToolCallJudge"/>）が「呼び出そうとしている」と読んだ JSON。分類器の答えでは実行しない。</summary>
    JudgedCall,

    /// <summary>道具名の無い、引数だけの JSON。どの道具かを推測せず、実行しない。ほかの種別と重なれば、そちらが勝つ。</summary>
    ArgsOnlyJson,
}

/// <summary>
/// 検閲する本文の範囲 [Start, End)。<paramref name="Calls"/> があれば、全部が既知の名前で引数も読める。
/// <paramref name="AttemptedName"/> は、呼び出しにできなかったときに読めた名前。<paramref name="ArgsBroken"/> は引数が読めない。
/// <paramref name="InDocFence"/> は言語タグ付きフェンスや引用のタグの中、<paramref name="InlineCode"/> はバッククオートの中
/// （どちらも著者が引用の印を付けた位置）。<paramref name="FenceInfo"/> は範囲を包むフェンスの情報文字列。
/// <paramref name="CoversProse"/> は範囲に散文を含みうること（先頭・末尾の位置の判定に数えない）。
/// <paramref name="InlineAlone"/> は、行がバッククオートの呼び出しだけであること。
/// </summary>
public sealed record CensorSpan(
    int Start, int End, CensorSpanKind Kind,
    IReadOnlyList<LlmToolCall>? Calls,
    string? AttemptedName,
    bool ArgsBroken,
    bool InDocFence,
    bool InlineCode = false,
    string? FenceInfo = null,
    bool CoversProse = false,
    bool InlineAlone = false)
{

    /// <summary>著者が引用や例示の印を付けているか。</summary>
    public bool Quoted => InDocFence || InlineCode;

    /// <summary>
    /// 封印を免れるか。文中でバッククオートに入れた引用だけが免れる。行がその呼び出しだけのものは、
    /// 呼び出しのつもりで、残すとモデルが書き方を真似るので封印する。
    /// </summary>
    public bool SealExempt => InlineCode && !InlineAlone;

    /// <summary>
    /// 先頭・末尾にあれば実行してよい形か。印の無いものと、```json などのフェンスに入れた呼び出しの JSON。
    /// バッククオートの中は実行しない（閉じの無いバッククオートが末尾の判定を満たすため）。
    /// </summary>
    public bool ExecutableInPlace => !InlineCode
        && (!InDocFence
            || (Kind is CensorSpanKind.FencedEnvelope or CensorSpanKind.Envelope
                && FenceInfo is { } info && ToolCallText.IsArgsFence(info)));
}

public static partial class ToolCallText
{
    /// <summary>範囲の数の上限。超えたら反復した壊れた出力とみなし、全体を1つにまとめる。</summary>
    private const int MaxCensorSpans = 8;

    /// <summary>
    /// 本文の呼び出しらしい断片を、位置を問わず列挙する（開始の昇順、重なりなし）。実行の判断より広く、形だけを問う
    /// （モデルは意図でなく形を真似る）。対象は、構造の標識（名前は問わない）と、既知の道具名の呼び出しの形。
    /// 裸の名前や、呼び出しのキーを持たない JSON は対象にしない。<paramref name="argShapes"/> を渡すと、
    /// 道具名の無い引数の JSON も拾う。
    /// </summary>
    public static IReadOnlyList<CensorSpan> ScanForCensor(string? content, IEnumerable<string> knownToolNames,
        IReadOnlyList<ToolArgShape>? argShapes = null, IReadOnlyList<JudgedSpan>? judged = null)
    {
        if (string.IsNullOrWhiteSpace(content))
            return [];
        return ScanForCensor(content, new KnownTools(knownToolNames, argShapes), depth: 0,
            new int[] { MaxTagPairAttempts }, argShapes, judged);
    }

    /// <summary>
    /// 判定器が呼び出しと読んだ区間。位置は <see cref="UnclaimedJsonSpans"/> が返す座標（改行を <c>\n</c> にした本文）。
    /// </summary>
    public readonly record struct JudgedSpan(int Start, int End, string? ToolName);

    /// <summary>
    /// どの検出も取らなかった JSON の塊（判定器の入力）。引用の印の中と、```json 以外の言語タグ付きフェンスは除く。
    /// 位置は改行を <c>\n</c> にした本文のもの。
    /// </summary>
    public static IReadOnlyList<(int Start, int End)> UnclaimedJsonSpans(string? content, IReadOnlyList<CensorSpan> claimed)
    {
        if (string.IsNullOrWhiteSpace(content))
            return [];
        var text = content.ReplaceLineEndings("\n");
        var result = new List<(int, int)>();
        foreach (var (start, end) in EnumerateTopLevelJsonValueSpans(text))
        {
            if (claimed.Any(c => start < c.End && c.Start < end))
                continue;
            if (InInlineCode(text, start))
                continue;
            if (FenceInfoAt(text, start) is { } info && !IsArgsFence(info))
                continue;
            if (!ContainsJsonObject(text[start..end]))
                continue;
            result.Add((start, end));
        }
        return result;
    }

    /// <summary>トップレベルの JSON の値（<c>{…}</c> と <c>[…]</c>）の範囲。</summary>
    private static IEnumerable<(int Start, int End)> EnumerateTopLevelJsonValueSpans(string text)
    {
        var depth = 0;
        var start = -1;
        var inString = false;
        var escape = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escape)
                    escape = false;
                else if (c == '\\')
                    escape = true;
                else if (c == '"')
                    inString = false;
                continue;
            }
            switch (c)
            {
                case '"':
                    if (depth > 0)
                        inString = true;
                    break;
                case '{':
                case '[':
                    if (depth == 0)
                        start = i;
                    depth++;
                    break;
                case '}':
                case ']':
                    if (depth > 0 && --depth == 0 && start >= 0)
                    {
                        yield return (start, i + 1);
                        start = -1;
                    }
                    break;
            }
        }
    }

    /// <summary>
    /// 文字列の値を持つオブジェクトを含む JSON か。名前は文字列でしか書けないので、数値だけの塊は判定器に送らない。
    /// </summary>
    private static bool ContainsJsonObject(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return HasObject(doc.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }

        static bool HasObject(JsonElement el) => el.ValueKind switch
        {
            JsonValueKind.Object => el.EnumerateObject().Any(p => p.Value.ValueKind == JsonValueKind.String || HasObject(p.Value)),
            JsonValueKind.Array => el.EnumerateArray().Any(HasObject),
            _ => false,
        };
    }

    /// <summary>タグ対の中身を辿る深さの上限（深いネストでスタックを食い尽くさない）。</summary>
    private const int MaxTagNestDepth = 8;

    /// <summary>任意名のタグ対を照合する総回数の上限（深さの上限だけでは、指数時間になる）。</summary>
    private const int MaxTagPairAttempts = 32;

    /// <summary>タグ対の中身を辿るときの走査。道具名の無い引数の網は掛けない（データを包んだ普通のタグを封印しない）。</summary>
    private static IReadOnlyList<CensorSpan> ScanForCensor(string content, HashSet<string> known, int depth, int[] pairAttempts)
        => ScanForCensor(content, known, depth, pairAttempts, argShapes: null, judged: null);

    private static IReadOnlyList<CensorSpan> ScanForCensor(string content, HashSet<string> known, int depth, int[] pairAttempts,
        IReadOnlyList<ToolArgShape>? argShapes, IReadOnlyList<JudgedSpan>? judged)
    {
        var text = content.ReplaceLineEndings("\n");

        // 候補は種別の優先順に受け付ける。重なる候補は分類を先勝ちにして、範囲だけを和集合にする。
        var accepted = new List<CensorSpan>();
        void Accept(CensorSpan candidate)
        {
            // 引用の印と器の種類は、種別ごとでなく、ここ1箇所で付ける。
            candidate = candidate with { InlineCode = candidate.InlineCode || InInlineCode(text, candidate.Start) };
            candidate = candidate with { InlineAlone = candidate.InlineAlone || (candidate.InlineCode && InlineCodeIsWholeLine(text, candidate.Start)) };
            candidate = candidate with { FenceInfo = candidate.FenceInfo ?? FenceInfoAt(text, candidate.Start) };
            var overlapping = new List<int>();
            for (var i = 0; i < accepted.Count; i++)
                if (candidate.Start < accepted[i].End && accepted[i].Start < candidate.End)
                    overlapping.Add(i);
            if (overlapping.Count == 0)
            {
                accepted.Add(candidate);
                return;
            }
            // 合流では、引用の印と散文を含む印は引き継ぐ。器の種類は実行を許す側にしか効かないので、食い違えば消す。
            var keeper = accepted[overlapping[0]];
            var start = candidate.Start;
            var end = candidate.End;
            var doc = candidate.InDocFence;
            var inline = candidate.InlineCode;
            var inlineAlone = candidate.InlineAlone;
            var fenceInfo = candidate.FenceInfo;
            var coversProse = keeper.CoversProse || keeper.ArgsBroken || candidate.CoversProse || candidate.ArgsBroken;
            foreach (var i in overlapping)
            {
                coversProse |= accepted[i].CoversProse || accepted[i].ArgsBroken;
                start = Math.Min(start, accepted[i].Start);
                end = Math.Max(end, accepted[i].End);
                doc |= accepted[i].InDocFence;
                inline |= accepted[i].InlineCode;
                inlineAlone |= accepted[i].InlineAlone;
                if (!string.Equals(fenceInfo, accepted[i].FenceInfo, StringComparison.OrdinalIgnoreCase))
                    fenceInfo = null;
            }
            // 範囲を広げた相手が同じ呼び出しでなければ、実行しない（途中の呼び出しが、端の呼び出しに化けないようにする）。
            if (keeper.Calls is { Count: > 0 } keptCalls
                && overlapping.Select(i => accepted[i]).Append(candidate)
                    .Any(p => (p.Start < keeper.Start || p.End > keeper.End) && !SameCalls(p.Calls, keptCalls)))
                keeper = keeper with { Calls = null, ArgsBroken = true, AttemptedName = keeper.AttemptedName ?? keptCalls[0].Name };
            for (var j = overlapping.Count - 1; j >= 0; j--)
                accepted.RemoveAt(overlapping[j]);
            accepted.Add(keeper with { Start = start, End = end, InDocFence = doc, InlineCode = inline, FenceInfo = fenceInfo, CoversProse = coversProse, InlineAlone = inlineAlone });
        }

        foreach (var c in EnumerateTagBlocks(text, known, depth, pairAttempts))
            Accept(c);
        foreach (var c in EnumerateFencedEnvelopes(text, known))
            Accept(c);
        foreach (var c in EnumerateEnvelopeSpans(text, known))
            Accept(c);
        foreach (var c in EnumerateSelfClosingCensor(text, known))
            Accept(c);
        foreach (var c in EnumerateAttributedElementCensor(text, known))
            Accept(c);
        foreach (var c in EnumerateNamedCallCensor(text, known))
            Accept(c);
        foreach (var c in EnumerateHeadingCallCensor(text, known))
            Accept(c);
        if (TailMirrorCensor(text, known) is { } mirror)
            Accept(mirror);
        foreach (var c in EnumerateMarkerCensor(text, known))
            Accept(c);
        // 判定器の区間。
        foreach (var j in judged ?? [])
        {
            if (j.Start < 0 || j.End > text.Length || j.Start >= j.End)
                continue;
            Accept(new CensorSpan(j.Start, j.End, CensorSpanKind.JudgedCall, null, j.ToolName, false, InDocumentationFence(text, j.Start)));
        }
        // 最も弱い種別は最後に受け付ける。
        foreach (var c in EnumerateArgsOnlyJsonCensor(text, known, argShapes))
            Accept(c);

        if (accepted.Count == 0)
            return [];
        // 道具名の無い引数の JSON は封印しないので、数にも、まとめる対象にも入れない。
        var strong = accepted.Where(a => a.Kind != CensorSpanKind.ArgsOnlyJson).ToList();
        if (strong.Count > MaxCensorSpans)
        {
            var first = strong.Min(a => a.Start);
            return [new CensorSpan(first, text.Length, CensorSpanKind.Marker, null, null, false, false)];
        }
        accepted.Sort((a, b) => a.Start.CompareTo(b.Start));
        return accepted;
    }

    /// <summary>範囲が本文の先頭にあるか（前に、ほかの範囲と空白しか無い）。</summary>
    public static bool SpanAtHead(string content, IReadOnlyList<CensorSpan> spans, CensorSpan span) =>
        OnlySpansAndWhitespace(content, spans, 0, span.Start);

    /// <summary>範囲が本文の末尾にあるか（後ろに、ほかの範囲と空白しか無い）。</summary>
    public static bool SpanAtTail(string content, IReadOnlyList<CensorSpan> spans, CensorSpan span) =>
        OnlySpansAndWhitespace(content, spans, span.End, content.Length);

    /// <summary>区間の中身が、範囲と空白だけか。</summary>
    private static bool OnlySpansAndWhitespace(string content, IReadOnlyList<CensorSpan> spans, int from, int to)
    {
        for (var i = from; i < to && i < content.Length; i++)
        {
            if (char.IsWhiteSpace(content[i]))
                continue;
            var inSpan = false;
            foreach (var s in spans)
            {
                if (i >= s.Start && i < s.End)
                {
                    inSpan = true;
                    i = s.End - 1;
                    break;
                }
            }
            if (!inSpan)
                return false;
        }
        return true;
    }


    /// <summary>
    /// tool_call(s) のタグ対と、中身が呼び出しの形の任意名のタグ対（<c>&lt;tool_code&gt;</c> など）。
    /// 閉じの無い開きは、tool_call(s) だけ行末までを取る。
    /// </summary>
    private static IEnumerable<CensorSpan> EnumerateTagBlocks(string text, HashSet<string> known, int depth, int[] pairAttempts)
    {
        foreach (var (open, close) in new[] { ("<tool_calls>", "</tool_calls>"), ("<tool_call>", "</tool_call>") })
        {
            var pos = 0;
            while (pos < text.Length)
            {
                var start = text.IndexOf(open, pos, StringComparison.OrdinalIgnoreCase);
                if (start < 0)
                    break;
                var closeIdx = text.IndexOf(close, start + open.Length, StringComparison.OrdinalIgnoreCase);
                if (closeIdx < 0)
                {
                    var lineEnd = text.IndexOf('\n', start);
                    yield return new CensorSpan(start, lineEnd < 0 ? text.Length : lineEnd, CensorSpanKind.TagBlock,
                        null, null, false, InDocumentationFence(text, start));
                    break;
                }
                var end = closeIdx + close.Length;
                var inner = text[(start + open.Length)..closeIdx];
                // この中身には別の予算を渡す（同じ子孫を外側の走査と二重に数えて、予算を使い切らないようにする）。
                // 素性は、実行できる呼び出し、JSON の呼び出し、名前だけの順に採る。
                var innerAttempts = new[] { MaxTagPairAttempts };
                var cls = ClassifyTagInner(inner, known, depth, innerAttempts);

                IReadOnlyList<LlmToolCall>? calls;
                string? attempted;
                bool broken;
                var usedInner = false;
                if (cls is { } c && c.Calls is { Count: > 0 })
                {
                    (calls, attempted, broken) = (c.Calls, c.Attempted, c.Broken);
                    usedInner = true;
                }
                else
                {
                    var env = ClassifyEnvelope(inner, known);
                    if (env.Calls is { Count: > 0 } || env.AttemptedName is { Length: > 0 })
                        (calls, attempted, broken) = env;
                    else if (cls is { } c2)
                    {
                        (calls, attempted, broken) = (c2.Calls, c2.Attempted, c2.Broken);
                        usedInner = true;
                    }
                    else
                        (calls, attempted, broken) = env;
                }
                yield return new CensorSpan(start, end,
                    usedInner && cls is { Heading: true } ? CensorSpanKind.HeadingCall : CensorSpanKind.TagBlock,
                    calls, attempted, broken,
                    InDocumentationFence(text, start) || cls is { Doc: true });
                pos = end;
            }
        }

        // 任意名のタグ対。
        var gpos = 0;
        while (gpos < text.Length)
        {
            var lt = text.IndexOf('<', gpos);
            if (lt < 0 || lt + 1 >= text.Length)
                break;
            var q = lt + 1;
            while (q < text.Length && IsTagNameChar(text[q]))
                q++;
            var name = text[(lt + 1)..q];
            if (name.Length == 0 || q >= text.Length || text[q] != '>'
                || name.Equals("tool_calls", StringComparison.OrdinalIgnoreCase)
                || name.Equals("tool_call", StringComparison.OrdinalIgnoreCase)
                || name.Equals("censored", StringComparison.OrdinalIgnoreCase))
            {
                gpos = lt + 1;
                continue;
            }
            if (--pairAttempts[0] < 0)
                yield break;
            // 閉じは、同名の入れ子を数えて対応するものを探す（外側のタグが残らないようにする）。
            var closeIdx = FindMatchingClose(text, name, q + 1);
            if (closeIdx < 0)
            {
                gpos = lt + 1;
                continue;
            }
            var closeLen = name.Length + 3;
            var inner = text[(q + 1)..closeIdx];
            if (ClassifyTagInner(inner, known, depth, pairAttempts) is { } cls)
            {
                yield return new CensorSpan(lt, closeIdx + closeLen,
                    cls.Heading ? CensorSpanKind.HeadingCall : CensorSpanKind.TagBlock,
                    cls.Calls, cls.Attempted, cls.Broken,
                    InDocumentationFence(text, lt) || QuoteTagNames.Contains(name) || cls.Doc);
                gpos = closeIdx + closeLen;
            }
            // 道具名そのもののタグ対。中身が空なら呼び出し、中身があれば、どの引数か決まらないので封印だけする。
            else if (known.Contains(name))
            {
                var call = string.IsNullOrWhiteSpace(inner) ? TryParseSelfClosingTag($"<{name}/>", known) : null;
                yield return new CensorSpan(lt, closeIdx + closeLen, CensorSpanKind.SelfClosingTag,
                    call is null ? null : [call], call is null ? ToolNameMatch.Canonical(known, name) : null, call is null,
                    InDocumentationFence(text, lt), CoversProse: !string.IsNullOrWhiteSpace(inner));
                gpos = closeIdx + closeLen;
            }
            else
            {
                gpos = lt + 1;
            }
        }
    }

    /// <summary>タグ名に使える文字（ハイフンを含む）。</summary>
    private static bool IsTagNameChar(char c) => IsAsciiIdentChar(c) || c == '-';

    /// <summary>コードの例を示す HTML のタグ名。中身の呼び出しは封印するが、実行しない。</summary>
    private static readonly HashSet<string> QuoteTagNames =
        new(StringComparer.OrdinalIgnoreCase) { "code", "pre", "samp", "kbd" };

    /// <summary>同名の入れ子を数えて、対応する閉じタグの位置を返す。無ければ -1。</summary>
    private static int FindMatchingClose(string text, string name, int from)
    {
        var openTag = $"<{name}>";
        var closeTag = $"</{name}>";
        var nesting = 1;
        var pos = from;
        while (pos < text.Length)
        {
            var nextOpen = text.IndexOf(openTag, pos, StringComparison.OrdinalIgnoreCase);
            var nextClose = text.IndexOf(closeTag, pos, StringComparison.OrdinalIgnoreCase);
            if (nextClose < 0)
                return -1;
            if (nextOpen >= 0 && nextOpen < nextClose)
            {
                nesting++;
                pos = nextOpen + openTag.Length;
                continue;
            }
            if (--nesting == 0)
                return nextClose;
            pos = nextClose + closeTag.Length;
        }
        return -1;
    }

    /// <summary>
    /// タグ対の中身が呼び出しの形かを判定する（違えば null）。呼び出しの体裁があるか、検出した範囲が空白以外の全部を
    /// 覆うときだけ肯定する。<c>Doc</c> は内側が引用の下にあること、<c>Heading</c> は中身が見出しの道具名だけであること。
    /// </summary>
    private static (IReadOnlyList<LlmToolCall>? Calls, string? Attempted, bool Broken, bool Doc, bool Heading)? ClassifyTagInner(string inner, HashSet<string> known, int depth, int[] pairAttempts)
    {
        if (string.IsNullOrWhiteSpace(inner) || depth >= MaxTagNestDepth)
            return null;
        // 先頭の < が無い自己終了タグ（NAME attr="v" />）も読む。
        if (TryBareSelfClosing(inner.Trim(), known) is { } bare)
            return bare.Call is { } c ? ([c], null, false, false, false) : (null, bare.Name, true, false, false);
        // JSON として読み切れないときは、先に再帰で走査する（中の引用のタグを見つけるため）。
        (string? Attempted, bool Broken)? envelopeFallback = null;
        if (ContainsToolCallEnvelope(inner, known))
        {
            var (calls, attempted, broken) = ClassifyEnvelope(inner, known);
            if (calls is not null)
                return (calls, null, false, false, false);
            if (attempted is not null)
                envelopeFallback = (attempted, broken);
        }
        var innerSpans = ScanForCensor(inner, known, depth + 1, pairAttempts);
        if (innerSpans.Count == 0 || !OnlySpansAndWhitespace(inner, innerSpans, 0, inner.Length))
            return envelopeFallback is { } fb ? (null, fb.Attempted, fb.Broken, false, false) : null;
        var flat = new List<LlmToolCall>();
        string? att = null;
        var brk = false;
        var doc = false;
        var allOk = true;
        var allHeading = true;
        foreach (var s in innerSpans)
        {
            if (s.Calls is { Count: > 0 } c)
            {
                flat.AddRange(c);
                doc |= s.InDocFence;
                allHeading = false;
                continue;
            }
            allOk = false;
            if (s.Kind != CensorSpanKind.HeadingCall)
                allHeading = false;
            att ??= s.AttemptedName;
            brk |= s.ArgsBroken || (s.Kind == CensorSpanKind.HeadingCall && known.Contains(s.AttemptedName ?? ""));
        }
        if (allOk && flat.Count > 0)
            return (flat, null, false, doc, false);
        return allHeading && att is not null
            ? (null, att, false, false, true)
            : (null, att, brk, false, false);
    }

    /// <summary>先頭の <c>&lt;</c> が無い自己終了タグを読む。名前が既知でなければ null。</summary>
    private static (LlmToolCall? Call, string Name)? TryBareSelfClosing(string text, HashSet<string> known)
    {
        if (text.Length < 3 || !text.EndsWith("/>", StringComparison.Ordinal) || !IsAsciiIdentChar(text[0]))
            return null;
        var i = SelfClosingNameEnd(text, 0, known);
        var name = text[..i];
        if (!known.Contains(name) || (i != text.Length - 2 && !char.IsWhiteSpace(text[i])))
            return null;
        return (TryParseSelfClosingTag("<" + text, known), ToolNameMatch.Canonical(known, name));
    }

    /// <summary>中身が呼び出しの体裁を備えた ``` フェンス。</summary>
    private static IEnumerable<CensorSpan> EnumerateFencedEnvelopes(string text, HashSet<string> known)
    {
        var opens = LineStartFences(text, 0).ToList();
        for (var i = 0; i < opens.Count - 1; i++)
        {
            var bodyStart = FenceBodyStart(text, opens[i]);
            var closeIdx = opens[i + 1];
            if (bodyStart >= closeIdx)
                continue;
            var inner = text[bodyStart..closeIdx];
            if (!ContainsToolCallEnvelope(inner, known))
                continue;
            var (calls, attempted, broken) = ClassifyEnvelope(inner, known);
            yield return new CensorSpan(opens[i], Math.Min(text.Length, closeIdx + 3), CensorSpanKind.FencedEnvelope,
                calls, attempted, broken, false);
            i++;
        }
    }

    /// <summary>
    /// 呼び出しの体裁を備えた <c>{…}</c> とその配列、波括弧で囲まない <c>tool_calls: [ … ]</c>。
    /// 配列は、括弧が残ると端の呼び出しが途中扱いになるので、中の <c>{…}</c> より先に返して全体を1つの範囲にする。
    /// </summary>
    private static IEnumerable<CensorSpan> EnumerateEnvelopeSpans(string text, HashSet<string> known)
    {
        var objects = EnumerateJsonObjectSpans(text).ToList();
        foreach (var array in EnumerateEnvelopeArraySpans(text, objects, known))
            yield return array;
        foreach (var (start, end) in objects)
        {
            var span = text[start..end];
            if (!ContainsToolCallEnvelope(span, known))
                continue;
            var (calls, attempted, broken) = ClassifyEnvelope(span, known);
            yield return new CensorSpan(start, end, CensorSpanKind.Envelope, calls, attempted, broken,
                InDocumentationFence(text, start));
        }
        var pos = 0;
        while (pos < text.Length)
        {
            var key = text.IndexOf("tool_calls", pos, StringComparison.OrdinalIgnoreCase);
            if (key < 0)
                break;
            var lineStart = text.LastIndexOf('\n', Math.Max(0, key - 1)) + 1;
            // オブジェクトのキーは上の走査が拾うので、ここは行頭の裸のキーだけ。
            var isBare = text[lineStart..key].All(char.IsWhiteSpace);
            if (isBare && LooseToolCallsKeyEndsAt(text, key) is int arrayOpen && MatchBracket(text, arrayOpen) is int close && close >= 0)
            {
                var inner = "{\"tool_calls\":" + text[arrayOpen..(close + 1)] + "}";
                var (calls, attempted, broken) = ClassifyEnvelope(inner, known);
                yield return new CensorSpan(key, close + 1, CensorSpanKind.Envelope, calls, attempted, broken,
                    InDocumentationFence(text, key));
                pos = close + 1;
                continue;
            }
            pos = key + "tool_calls".Length;
        }
    }

    /// <summary>
    /// 全要素が単体でも呼び出しとして読める <c>[ … ]</c>。1つでも読めなければ返さない（一部だけ実行しない）。
    /// <c>tool_calls:</c> の値の配列は、キーごと読む側に任せる。
    /// </summary>
    private static IEnumerable<CensorSpan> EnumerateEnvelopeArraySpans(
        string text, IReadOnlyList<(int Start, int End)> objects, HashSet<string> known)
    {
        for (var first = 0; first < objects.Count; first++)
        {
            var open = PreviousNonSpace(text, objects[first].Start);
            if (open < 0 || text[open] != '[' || FollowsToolCallsKey(text, open))
                continue;
            var last = first;
            var next = NextNonSpace(text, objects[last].End);
            while (last + 1 < objects.Count && next < text.Length && text[next] == ','
                && NextNonSpace(text, next + 1) == objects[last + 1].Start)
            {
                last++;
                next = NextNonSpace(text, objects[last].End);
            }
            if (next >= text.Length || text[next] != ']')
                continue;
            var allCalls = objects.Skip(first).Take(last - first + 1).All(o =>
            {
                var element = text[o.Start..o.End];
                return ContainsToolCallEnvelope(element, known) && ClassifyEnvelope(element, known).Calls is not null;
            });
            if (!allCalls)
                continue;
            var (calls, attempted, broken) = ClassifyEnvelope(text[open..(next + 1)], known);
            yield return new CensorSpan(open, next + 1, CensorSpanKind.Envelope, calls, attempted, broken,
                InDocumentationFence(text, open));
        }

        static int PreviousNonSpace(string text, int pos)
        {
            var i = pos - 1;
            while (i >= 0 && char.IsWhiteSpace(text[i]))
                i--;
            return i;
        }

        static int NextNonSpace(string text, int pos)
        {
            while (pos < text.Length && char.IsWhiteSpace(text[pos]))
                pos++;
            return pos;
        }

        static bool FollowsToolCallsKey(string text, int open)
        {
            var colon = PreviousNonSpace(text, open);
            if (colon < 0 || text[colon] != ':')
                return false;
            var key = text.AsSpan(0, colon).TrimEnd().TrimEnd('"');
            return key.EndsWith(ToolCallsKey, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>自己終了タグ。既知の名前なら呼び出しとして読む。</summary>
    private static IEnumerable<CensorSpan> EnumerateSelfClosingCensor(string text, HashSet<string> known)
    {
        foreach (var (start, end) in EnumerateSelfClosingTagSpans(text, known))
        {
            var tag = text[start..end];
            var name = tag[1..SelfClosingNameEnd(tag, 1, known)];
            if (known.Contains(name) && TryParseSelfClosingTag(tag, known) is { } call)
                yield return new CensorSpan(start, end, CensorSpanKind.SelfClosingTag, [call], null, false,
                    InDocumentationFence(text, start));
            else
                yield return new CensorSpan(start, end, CensorSpanKind.SelfClosingTag,
                    null, name, ArgsBroken: known.Contains(name), InDocumentationFence(text, start));
        }
    }

    /// <summary>
    /// 道具名を要素名にして、引数を属性で書いた要素（<c>&lt;noop reason="…"&gt;&lt;/noop&gt;</c>）。
    /// 中身が空白だけなら自己終了タグと同じに読み、中身があれば封印だけする。
    /// </summary>
    private static IEnumerable<CensorSpan> EnumerateAttributedElementCensor(string text, HashSet<string> known)
    {
        var pos = 0;
        while (pos < text.Length)
        {
            var lt = text.IndexOf('<', pos);
            if (lt < 0 || lt + 1 >= text.Length)
                yield break;
            pos = lt + 1;
            var nameEnd = SelfClosingNameEnd(text, lt + 1, known);
            var written = text[(lt + 1)..nameEnd];
            if (written.Length == 0 || !known.Contains(written) || nameEnd >= text.Length || !char.IsWhiteSpace(text[nameEnd]))
                continue;
            var name = ToolNameMatch.Canonical(known, written);
            var closeTag = $"</{written}>";
            var gt = text.IndexOf('>', nameEnd);
            var tagClosed = gt >= 0 && !text.AsSpan(nameEnd, gt - nameEnd).Contains('<');
            if (tagClosed && text[gt - 1] == '/')
                continue;
            var close = tagClosed ? text.IndexOf(closeTag, gt + 1, StringComparison.OrdinalIgnoreCase) : -1;
            if (close < 0)
            {
                // 閉じの無い開きタグ。属性の書き出しがあるものだけを拾い、実行しない。
                if (!LooksLikeAttributeStart(text, nameEnd))
                    continue;
                // `>` で閉じていればタグだけを、本文の終わりまで閉じなければ末尾までを封印する。
                var (tagEnd, terminated) = OpenTagEnd(text, nameEnd);
                if (tagEnd < 0)
                    continue;
                yield return new CensorSpan(lt, tagEnd, CensorSpanKind.SelfClosingTag, null, name, true,
                    InDocumentationFence(text, lt), CoversProse: !terminated);
                pos = tagEnd;
                continue;
            }
            var end = close + closeTag.Length;
            var inner = text[(gt + 1)..close];
            LlmToolCall? call = null;
            if (string.IsNullOrWhiteSpace(inner))
                call = TryParseSelfClosingTag($"<{written}{text[nameEnd..gt]}/>", known);
            yield return new CensorSpan(lt, end, CensorSpanKind.SelfClosingTag,
                call is null ? null : [call], call is null ? name : null, call is null, InDocumentationFence(text, lt),
                CoversProse: !string.IsNullOrWhiteSpace(inner));
            pos = end;
        }
    }

    /// <summary>名前の直後が、属性の書き出し（<c>識別子=</c>）か。</summary>
    private static bool LooksLikeAttributeStart(string text, int pos)
    {
        while (pos < text.Length && char.IsWhiteSpace(text[pos]))
            pos++;
        var start = pos;
        while (pos < text.Length && IsTagNameChar(text[pos]))
            pos++;
        if (pos == start)
            return false;
        while (pos < text.Length && (text[pos] == ' ' || text[pos] == '\t'))
            pos++;
        return pos < text.Length && text[pos] == '=';
    }

    /// <summary>
    /// 開きタグの終わり（排他）。<c>/&gt;</c> で閉じるものは -1。引用符は <c>=</c> の直後のものだけを値の囲みとみなす
    /// （<c>reason=don't</c> で後ろの散文まで飲み込まない）。
    /// </summary>
    private static (int End, bool Terminated) OpenTagEnd(string text, int from)
    {
        char quote = '\0';
        var afterEquals = false;
        for (var i = from; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
                continue;
            }
            if (char.IsWhiteSpace(c))
                continue;
            var wasAfterEquals = afterEquals;
            afterEquals = c == '=';
            switch (c)
            {
                case '"' or '\'' when wasAfterEquals:
                    quote = c;
                    break;
                case '>':
                    return text[i - 1] == '/' ? (-1, true) : (i + 1, true);
                case '<':
                    return (i, true);
            }
        }
        return (text.Length, false);
    }

    /// <summary>既知の道具名の <c>NAME {…}</c>／<c>NAME(kwargs)</c>。直前の装飾も範囲に含める。</summary>
    private static IEnumerable<CensorSpan> EnumerateNamedCallCensor(string text, HashSet<string> known)
    {
        // 本文に書かれた綴りで探す（`no_op` のような揺れを拾う）。呼び出しの名前は正規の綴りにする。
        foreach (var written in NamesWrittenIn(text, known))
        {
            var name = ToolNameMatch.Canonical(known, written);
            foreach (var (nameStart, braceIdx) in EnumerateNameBraces(text, written))
            {
                var closeIdx = FindBalancedEnd(text, braceIdx, '{', '}');
                var end = closeIdx >= 0 ? closeIdx + 1 : LineEnd(text, braceIdx);
                var raw = closeIdx >= 0 ? text[braceIdx..(closeIdx + 1)] : "";
                var args = closeIdx >= 0 ? RepairArgsJson(raw) : "{}";
                // 直せない引数でも、道具名の直後の波括弧は呼び出しのつもりとみて、封印する（実行はしない）。
                var innerEmpty = raw.Length <= 2 || string.IsNullOrWhiteSpace(raw.Length >= 2 ? raw[1..^1] : "");
                var broken = closeIdx < 0 || (!innerEmpty && args.Trim() == "{}");
                yield return new CensorSpan(DecorationStart(text, nameStart), end, CensorSpanKind.NamedCall,
                    broken ? null : [new LlmToolCall("text_c", name, args)], broken ? name : null, broken,
                    InDocumentationFence(text, nameStart));
            }

            foreach (var (nameStart, parenIdx) in EnumerateNameParens(text, written))
            {
                var inner = ExtractBalancedParens(text, parenIdx, out var closeIdx);
                if (inner is null)
                {
                    // 閉じ括弧が無いまま本文が終わった形は、引数の書き出しがあるときだけ末尾まで封印する。
                    if (LooksLikeKwargsStart(text, parenIdx + 1))
                        yield return new CensorSpan(DecorationStart(text, nameStart), text.Length, CensorSpanKind.NamedCall,
                            null, name, true, InDocumentationFence(text, nameStart), CoversProse: true);
                    continue;
                }
                if (string.IsNullOrWhiteSpace(inner))
                    continue;
                var end = closeIdx >= 0 ? closeIdx + 1 : LineEnd(text, parenIdx);
                var kwargs = KwargsToJson(inner);
                yield return new CensorSpan(DecorationStart(text, nameStart), end, CensorSpanKind.NamedCall,
                    kwargs is null ? null : [new LlmToolCall("text_c", name, kwargs)], kwargs is null ? name : null,
                    kwargs is null, InDocumentationFence(text, nameStart));
            }
        }

        static int LineEnd(string text, int pos)
        {
            var nl = text.IndexOf('\n', pos);
            return nl < 0 ? text.Length : nl;
        }

        static bool LooksLikeKwargsStart(string text, int pos)
        {
            while (pos < text.Length && char.IsWhiteSpace(text[pos]))
                pos++;
            if (pos >= text.Length)
                return false;
            if (text[pos] is '"' or '\'')
                return true;
            var k = pos;
            while (k < text.Length && (IsAsciiIdentChar(text[k])))
                k++;
            if (k == pos)
                return false;
            while (k < text.Length && text[k] is ' ' or '\t')
                k++;
            return k < text.Length && text[k] == '=';
        }
    }

    private static bool SameCalls(IReadOnlyList<LlmToolCall>? a, IReadOnlyList<LlmToolCall> b)
        => a is not null && a.Count == b.Count
           && a.Zip(b).All(x => ToolNameMatch.Comparer.Equals(x.First.Name, x.Second.Name)
                                && string.Equals(x.First.ArgumentsJson, x.Second.ArgumentsJson, StringComparison.Ordinal));

    /// <summary>本文の識別子のうち、道具名に一致するものを書かれた綴りのまま返す（ハイフンで割った部分も候補）。</summary>
    private static IEnumerable<string> NamesWrittenIn(string text, HashSet<string> known)
    {
        // 重複は字面でまとめる（波括弧の走査は、大文字小文字を区別する）。
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        while (i < text.Length)
        {
            if (!IsAsciiIdentChar(text[i]))
            {
                i++;
                continue;
            }
            var start = i;
            while (i < text.Length && (IsAsciiIdentChar(text[i]) || (text[i] == '-' && i + 1 < text.Length && IsAsciiIdentChar(text[i + 1]))))
                i++;
            var word = text[start..i];
            foreach (var cand in word.Contains('-') ? [word, .. word.Split('-')] : new[] { word })
            {
                if (cand.Length > 0 && known.Contains(cand) && seen.Add(cand))
                    yield return cand;
            }
        }
    }

    /// <summary>直前の装飾まで、範囲の開始を広げる。</summary>
    private static int DecorationStart(string text, int nameStart)
    {
        var p = nameStart;
        for (var n = 0; n < 2; n++)
        {
            var q = p;
            while (q > 0 && (text[q - 1] == ' ' || text[q - 1] == '\t'))
                q--;
            var hit = ToolDecorations.FirstOrDefault(d => q >= d.Length && text.AsSpan(q - d.Length, d.Length).SequenceEqual(d));
            if (hit is null)
                break;
            p = q - hit.Length;
        }
        return p;
    }

    /// <summary>Markdown の見出しの行が、既知の道具名だけのもの。</summary>
    private static IEnumerable<CensorSpan> EnumerateHeadingCallCensor(string text, HashSet<string> known)
    {
        var lineStart = 0;
        while (lineStart <= text.Length)
        {
            var lineEnd = text.IndexOf('\n', lineStart);
            if (lineEnd < 0)
                lineEnd = text.Length;
            var p = lineStart;
            while (p < lineEnd && (text[p] == ' ' || text[p] == '\t'))
                p++;
            var hashStart = p;
            while (p < lineEnd && text[p] == '#')
                p++;
            if (p - hashStart is >= 1 and <= 6)
            {
                while (p < lineEnd && (text[p] == ' ' || text[p] == '\t'))
                    p++;
                var nameStart = p;
                while (p < lineEnd && IsAsciiIdentChar(text[p]))
                    p++;
                var name = text[nameStart..p];
                var restBlank = true;
                for (var r = p; r < lineEnd && restBlank; r++)
                    restBlank = char.IsWhiteSpace(text[r]);
                if (name.Length > 0 && restBlank && known.Contains(name))
                    yield return new CensorSpan(hashStart, p, CensorSpanKind.HeadingCall, null, name, false,
                        InDocumentationFence(text, hashStart));
            }
            if (lineEnd >= text.Length)
                break;
            lineStart = lineEnd + 1;
        }
    }

    /// <summary>本文が <c>{…}</c> と道具名で終わる形。</summary>
    private static CensorSpan? TailMirrorCensor(string text, HashSet<string> known)
    {
        var end = text.Length;
        while (end > 0 && char.IsWhiteSpace(text[end - 1]))
            end--;
        if (end == 0 || !IsAsciiIdentChar(text[end - 1]))
            return null;
        var wordStart = end;
        while (wordStart > 0 && IsAsciiIdentChar(text[wordStart - 1]))
            wordStart--;
        var name = text[wordStart..end];
        if (!known.Contains(name))
            return null;
        var q = wordStart;
        while (q > 0 && char.IsWhiteSpace(text[q - 1]))
            q--;
        if (q == 0 || text[q - 1] != '}' || LastJsonObjectEndingAt(text, q) is not (int objStart, int objEnd))
            return null;
        var args = RepairArgsJson(text[objStart..objEnd]);
        return new CensorSpan(objStart, end, CensorSpanKind.TailMirror,
            [new LlmToolCall("text_c", ToolNameMatch.Canonical(known, name), args)], null, false, InDocumentationFence(text, objStart));
    }

    /// <summary>
    /// 制御トークンなどの標識から行末まで（対にならない断片を拾う）。呼び出しの記法とみなせて、道具名が読めれば名前も残す。
    /// </summary>
    private static IEnumerable<CensorSpan> EnumerateMarkerCensor(string text, HashSet<string> known)
    {
        var lineStart = 0;
        while (lineStart <= text.Length)
        {
            var lineEnd = text.IndexOf('\n', lineStart);
            if (lineEnd < 0)
                lineEnd = text.Length;
            var line = text[lineStart..lineEnd];
            if (MarkerStart(line) is var (idx, qualified) && idx >= 0)
            {
                var start = lineStart + idx;
                yield return new CensorSpan(start, lineEnd, CensorSpanKind.Marker, null,
                    qualified ? FirstKnownName(text[start..lineEnd], known) : null,
                    false, InDocumentationFence(text, start));
            }
            if (lineEnd >= text.Length)
                break;
            lineStart = lineEnd + 1;
        }
    }

    /// <summary>
    /// 道具名の無い引数だけの JSON：呼び出しの体裁が無く、キーが登録した道具の引数の形に合うトップレベルのオブジェクト。
    /// 見た目でなくスキーマで判定する（データの引用を巻き添えにしない）。```json の中も対象にする。
    /// </summary>
    private static IEnumerable<CensorSpan> EnumerateArgsOnlyJsonCensor(string text, HashSet<string> known, IReadOnlyList<ToolArgShape>? argShapes)
    {
        if (argShapes is null || argShapes.Count == 0)
            yield break;
        foreach (var (start, end) in EnumerateTopLevelJsonObjectSpans(text))
        {
            var span = text[start..end];
            if (ContainsToolCallEnvelope(span, known))
                continue;
            if (FenceInfoAt(text, start) is { } info && !IsArgsFence(info))
                continue;
            if (!LooksLikeArgsOnlyObject(span, argShapes))
                continue;
            yield return new CensorSpan(start, end, CensorSpanKind.ArgsOnlyJson, null, null, false, false);
        }
    }

    /// <summary>
    /// トップレベルの <c>{…}</c>。閉じる <c>[…]</c> の中のものは除く（閉じない <c>[</c> は配列とみなさない）。
    /// </summary>
    private static IEnumerable<(int Start, int End)> EnumerateTopLevelJsonObjectSpans(string text)
    {
        var objects = new List<(int Start, int End, int OpenBracket)>();
        var closedBrackets = new HashSet<int>();
        var bracketStack = new Stack<int>();
        var depth = 0;
        var start = -1;
        var inString = false;
        var escape = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escape)
                    escape = false;
                else if (c == '\\')
                    escape = true;
                else if (c == '"')
                    inString = false;
                continue;
            }
            switch (c)
            {
                case '"':
                    inString = true;
                    break;
                case '[':
                    if (depth == 0)
                        bracketStack.Push(i);
                    break;
                case ']':
                    if (depth == 0 && bracketStack.Count > 0)
                        closedBrackets.Add(bracketStack.Pop());
                    break;
                case '{':
                    if (depth == 0)
                        start = i;
                    depth++;
                    break;
                case '}':
                    if (depth > 0)
                    {
                        depth--;
                        if (depth == 0 && start >= 0)
                            objects.Add((start, i + 1, bracketStack.Count > 0 ? bracketStack.Peek() : -1));
                    }
                    break;
            }
        }
        foreach (var (s, e, open) in objects)
        {
            if (open >= 0 && closedBrackets.Contains(open))
                continue;
            yield return (s, e);
        }
    }

    /// <summary>
    /// ```json などのフェンスから実行してよい、厳密な呼び出しの JSON か。同じキーの重複、同じ役の器の同居、
    /// オブジェクトでない引数は拒む（表示で目立つ値と、実行される値が食い違わないようにする）。
    /// </summary>
    public static bool IsStrictJsonEnvelope(IEnumerable<string> knownNames, string fenceBody)
    {
        var known = new HashSet<string>(knownNames, ToolNameMatch.Comparer);
        try
        {
            using var doc = JsonDocument.Parse(fenceBody);
            return NoDuplicateKeys(doc.RootElement, depth: 0) && StrictEnvelopeElement(doc.RootElement, depth: 0, known);
        }
        catch (JsonException)
        {
            return false;
        }

        // 復元が辿る包みを、同じ形と深さの上限で辿る。
        static bool StrictEnvelopeElement(JsonElement el, int depth, HashSet<string> known)
        {
            if (depth > 4)
                return false;
            switch (el.ValueKind)
            {
                case JsonValueKind.Array:
                    if (el.GetArrayLength() == 0)
                        return false;
                    foreach (var item in el.EnumerateArray())
                        if (item.ValueKind != JsonValueKind.Object || !StrictEnvelopeElement(item, depth + 1, known))
                            return false;
                    return true;
                case JsonValueKind.Object:
                    var wrappers = 0;
                    var names = 0;
                    var args = 0;
                    var others = 0;
                    // id／type／index は、OpenAI の形のメタ情報。
                    var nonMetaOthers = 0;
                    foreach (var prop in el.EnumerateObject())
                    {
                        if (prop.NameEquals(ToolCallsKey))
                        {
                            if (prop.Value.ValueKind != JsonValueKind.Array || !StrictEnvelopeElement(prop.Value, depth + 1, known))
                                return false;
                            wrappers++;
                            continue;
                        }
                        if ((prop.NameEquals("function") || prop.NameEquals("tool_call")) && prop.Value.ValueKind == JsonValueKind.Object)
                        {
                            if (!StrictEnvelopeElement(prop.Value, depth + 1, known))
                                return false;
                            wrappers++;
                            continue;
                        }
                        var isArgs = false;
                        foreach (var argsKey in ArgsKeys)
                        {
                            if (!prop.NameEquals(argsKey))
                                continue;
                            if (prop.Value.ValueKind != JsonValueKind.Object)
                                return false;
                            isArgs = true;
                        }
                        if (isArgs)
                        {
                            args++;
                            continue;
                        }
                        var isName = false;
                        foreach (var (key, _) in NameKeys)
                            if (prop.NameEquals(key))
                                isName = true;
                        if (isName)
                        {
                            names++;
                            continue;
                        }
                        // 値が道具名の文字列は、2つ目の名前の候補として数える。
                        if (prop.Value.ValueKind == JsonValueKind.String
                            && !ContentKeys.Any(k => string.Equals(k, prop.Name, StringComparison.OrdinalIgnoreCase))
                            && prop.Value.GetString() is { } str && known.Contains(str))
                        {
                            names++;
                            continue;
                        }
                        others++;
                        if (!(prop.NameEquals("id") || prop.NameEquals("type") || prop.NameEquals("index")))
                            nonMetaOthers++;
                    }
                    if (wrappers > 1 || names > 1 || args > 1)
                        return false;
                    if (wrappers == 1 && (names > 0 || args > 0 || nonMetaOthers > 0))
                        return false;
                    if (args == 1 && others > 0)
                        return false;
                    if (wrappers == 0 && names == 0 && args == 0 && others == 0)
                        return false;
                    return true;
                default:
                    return false;
            }
        }

        // 読み取る側は同名の最後のキーを採るので、重複があれば拒む。
        static bool NoDuplicateKeys(JsonElement el, int depth)
        {
            if (depth > 16)
                return false;
            switch (el.ValueKind)
            {
                case JsonValueKind.Object:
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var prop in el.EnumerateObject())
                    {
                        if (!seen.Add(prop.Name) || !NoDuplicateKeys(prop.Value, depth + 1))
                            return false;
                    }
                    return true;
                case JsonValueKind.Array:
                    foreach (var item in el.EnumerateArray())
                        if (!NoDuplicateKeys(item, depth + 1))
                            return false;
                    return true;
                default:
                    return true;
            }
        }
    }

    /// <summary>``` フェンスの開き行と閉じ行を除いた中身。フェンスでなければそのまま。</summary>
    public static string FenceInner(string fenced)
    {
        var text = fenced.Trim();
        if (!text.StartsWith("```", StringComparison.Ordinal))
            return fenced;
        var firstNewline = text.IndexOf('\n');
        if (firstNewline < 0)
            return "";
        var body = text[(firstNewline + 1)..];
        var closeIdx = body.LastIndexOf("```", StringComparison.Ordinal);
        return closeIdx < 0 ? body : body[..closeIdx];
    }

    /// <summary>引数の JSON を包むフェンスか（言語タグなし、<c>tool_code</c>、<c>json</c>）。</summary>
    public static bool IsArgsFence(string fenceInfo) =>
        IsToolFence(fenceInfo) || fenceInfo.Equals("json", StringComparison.OrdinalIgnoreCase);

    /// <summary>キーの集合がどれかの道具の引数の形に合うオブジェクトか。</summary>
    private static bool LooksLikeArgsOnlyObject(string json, IReadOnlyList<ToolArgShape> argShapes)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prop in doc.RootElement.EnumerateObject())
                keys.Add(prop.Name);
            return ToolArgShapes.AnyMatches(argShapes, keys);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// <paramref name="pos"/> がインラインコードの中か。開きと同じ長さのバッククオートでだけ閉じる。
    /// 行頭の3個以上はフェンス。閉じが無ければ行末まで中とみなす。
    /// </summary>
    private static bool InInlineCode(string text, int pos)
    {
        if (pos <= 0 || pos > text.Length)
            return false;
        var lineStart = text.LastIndexOf('\n', pos - 1) + 1;
        var openLen = 0;
        for (var i = lineStart; i < pos; i++)
        {
            if (text[i] != '`')
                continue;
            var runStart = i;
            var run = 0;
            while (i < pos && text[i] == '`')
            {
                run++;
                i++;
            }
            i--;
            var atLineHead = text.AsSpan(lineStart, runStart - lineStart).IsWhiteSpace();
            if (run >= 3 && atLineHead)
                continue;
            if (openLen == 0)
                openLen = run;
            else if (run == openLen)
                openLen = 0;
        }
        return openLen != 0;
    }

    /// <summary>その行が、インラインコード1つだけでできているか。</summary>
    private static bool InlineCodeIsWholeLine(string text, int pos)
    {
        var lineStart = pos <= 0 ? 0 : text.LastIndexOf('\n', Math.Min(pos, text.Length) - 1) + 1;
        var lineEnd = text.IndexOf('\n', lineStart);
        var line = text[lineStart..(lineEnd < 0 ? text.Length : lineEnd)].Trim();
        if (line.Length == 0 || line[0] != '`')
            return false;
        var run = 0;
        while (run < line.Length && line[run] == '`')
            run++;
        if (run >= 3)
            return false;
        var fence = new string('`', run);
        var close = line.IndexOf(fence, run, StringComparison.Ordinal);
        if (close < 0)
            return true;
        while (close >= 0 && close + run < line.Length && line[close + run] == '`')
        {
            var skip = close;
            while (skip < line.Length && line[skip] == '`')
                skip++;
            close = line.IndexOf(fence, skip, StringComparison.Ordinal);
        }
        return close < 0 || close + run == line.Length;
    }

    /// <summary>
    /// 行内の標識の開始位置と、呼び出しの記法とみなせるか。<c>tool_call:</c> のような綴りは識別子の先頭まで戻し、
    /// <c>Recall:</c> のような単語の一部は標識の位置のまま、名前を拾わない。
    /// </summary>
    private static (int Start, bool Qualified) MarkerStart(string line)
    {
        var idx = EarliestMarkerIndex(line);
        if (idx < 0 || line[idx] == '<')
            return (idx, true);
        var start = idx;
        while (start > 0 && (char.IsAsciiLetterOrDigit(line[start - 1]) || line[start - 1] == '_'))
            start--;
        if (start == idx)
            return (idx, true);
        return line[idx - 1] == '_' ? (start, true) : (idx, false);
    }

    /// <summary>区間の中の最初の道具名（書かれたままの綴り）。</summary>
    private static string? FirstKnownName(string span, HashSet<string> known)
    {
        for (var i = 0; i < span.Length; i++)
        {
            if (!char.IsAsciiLetter(span[i]) && span[i] != '_')
                continue;
            var end = i;
            while (end < span.Length && (char.IsAsciiLetterOrDigit(span[end]) || span[end] == '_'))
                end++;
            var word = span[i..end];
            if (known.Contains(word))
                return word;
            i = end;
        }
        return null;
    }

    /// <summary>呼び出しの JSON を分類する。全要素が読めたときだけ Calls を返す（一部だけ実行しない）。</summary>
    private static (IReadOnlyList<LlmToolCall>? Calls, string? AttemptedName, bool ArgsBroken) ClassifyEnvelope(
        string inner, HashSet<string> known)
    {
        if (ParseEnvelopeText(inner, known, out var consumed) is { Count: > 0 } calls
            && string.IsNullOrWhiteSpace(inner[consumed..]))
            return (calls, null, false);
        foreach (var json in EnumerateJsonObjects(inner))
        {
            if (ShapeRejectedName(json, known) is { } rejected)
                return (null, rejected, false);
            if (TryExtractAttemptedName(json, known) is { } name)
                return (null, name, known.Contains(name));
        }
        return (null, null, false);
    }

    /// <summary>名前のキーの値を、既知かを問わず取り出す（フィードバック用）。</summary>
    private static string? TryExtractAttemptedName(string json, HashSet<string> known)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return AttemptedNameOf(doc.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }

        string? AttemptedNameOf(JsonElement root)
        {
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in root.EnumerateArray())
                {
                    if (AttemptedNameOf(el) is { } n)
                        return n;
                }
                return null;
            }
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            if (root.TryGetProperty("tool_calls", out var tc) && tc.ValueKind == JsonValueKind.Array)
                return AttemptedNameOf(tc);
            if (root.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
                return AttemptedNameOf(fn);
            if (root.TryGetProperty("tool_call", out var tco) && tco.ValueKind == JsonValueKind.Object)
                return AttemptedNameOf(tco);
            string? nameKey = null;
            var nameEl = default(JsonElement);
            foreach (var (key, _) in NameKeys)
            {
                if (root.TryGetProperty(key, out var n))
                {
                    nameKey = key;
                    nameEl = n;
                    break;
                }
            }
            if (nameKey is not null)
                return nameEl.ValueKind == JsonValueKind.String ? nameEl.GetString() : null;
            return FindNameishValue(root, known);
        }
    }
}

