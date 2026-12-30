using System.Text.Json;
using System.Text.RegularExpressions;
using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Agents;

/// <summary>
/// 既知の道具名の集合（正規化して一致・<see cref="ToolNameMatch.Comparer"/>）と、引数の形の台帳。
/// 復元と検閲の内部関数が集合を受け渡すので、台帳も同じ器で運ぶ。台帳が null なら、台帳なし。
/// </summary>
internal sealed class KnownTools : HashSet<string>
{
    /// <summary>登録した道具の引数の形（null なら台帳なし）。</summary>
    public IReadOnlyList<ToolArgShape>? ArgShapes { get; }

    public KnownTools(IEnumerable<string> names, IReadOnlyList<ToolArgShape>? argShapes)
        : base(names, ToolNameMatch.Comparer)
    {
        ArgShapes = argShapes;
    }
}

/// <summary>
/// 本文にテキストとして書かれた道具の呼び出しを読む。構造化された <c>tool_calls</c> を出せないモデルは
/// <c>post_message {"body":…}</c> のように本文へ書くことがあり、そのままだと実行されず、生の引数がチャンネルへ漏れる。
/// 既知の道具名に一致するものだけを <see cref="LlmToolCall"/> に復元する。
/// </summary>
public static partial class ToolCallText
{
    // Qwen 系のモデルが使う <tool_call>…</tool_call>。
    [GeneratedRegex(@"<tool_call>(.*?)</tool_call>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ToolCallTag();

    /// <summary>
    /// 本文全体を対象に、道具の呼び出しを復元する（無ければ空）。名前が <paramref name="knownToolNames"/> に一致するものだけ。
    /// 道具名を台帳に無いキーの値で書いた呼び出しは、残りのキーがその道具の引数の形（<paramref name="argShapes"/>）に
    /// 合うときだけ復元する（台帳が無ければ、残りが空のときだけ）。
    /// </summary>
    public static IReadOnlyList<LlmToolCall> TryParse(string? content, IEnumerable<string> knownToolNames,
        IReadOnlyList<ToolArgShape>? argShapes = null)
    {
        var calls = new List<LlmToolCall>();
        if (string.IsNullOrWhiteSpace(content))
            return calls;
        var known = new KnownTools(knownToolNames, argShapes);
        if (known.Count == 0)
            return calls;

        foreach (Match m in ToolCallTag().Matches(content))
            foreach (var json in EnumerateJsonObjects(m.Groups[1].Value))
                if (TryNameArgs(json, known, calls))
                    break;
        if (calls.Count > 0)
            return calls;

        foreach (var json in EnumerateJsonObjects(content))
            TryNameArgs(json, known, calls);
        if (calls.Count > 0)
            return calls;

        var head = content.TrimStart();
        foreach (var name in known)
        {
            if (!head.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                continue;
            var rest = head[name.Length..].TrimStart(' ', '\t', '\r', '\n', ':', '(', '=');
            var obj = EnumerateJsonObjects(rest).FirstOrDefault();
            if (obj is not null)
            {
                calls.Add(new LlmToolCall($"text_{calls.Count}", name, obj));
                return calls;
            }
        }

        foreach (var name in known)
        {
            // 引数を修復できなくても空の {} で拾う。生のまま配達せず道具に渡し、不足は道具の側が報告する。
            var braceIdx = FindNameBeforeBrace(content, name);
            if (braceIdx < 0)
                continue;
            var raw = EnumerateJsonObjects(content[braceIdx..]).FirstOrDefault();
            if (raw is not null)
                calls.Add(new LlmToolCall($"text_{calls.Count}", name, RepairArgsJson(raw)));
        }
        if (calls.Count > 0)
            return calls;

        foreach (var name in known)
        {
            // name(key=value) の形は、単独の行で、全部の引数が読めるときだけ復元する（文中の例示を実行しない）。
            foreach (var (nameStart, parenIdx) in EnumerateNameParens(content, name))
            {
                var inner = ExtractBalancedParens(content, parenIdx, out var closeIdx);
                if (inner is null || string.IsNullOrWhiteSpace(inner))
                    continue;
                if (!IsStandaloneCall(content, nameStart, closeIdx))
                    continue;
                // ```python などの言語タグ付きフェンスの中は、文書の例。
                if (FenceInfoAt(content, nameStart) is { } fenceInfo && !IsToolFence(fenceInfo))
                    continue;
                var json = KwargsToJson(inner);
                if (json is not null)
                    calls.Add(new LlmToolCall($"text_{calls.Count}", name, json));
            }
        }
        return calls;
    }

    /// <summary>
    /// 本文の末尾に続けて置かれた呼び出しを剥がして復元し、残り（<c>Remainder</c>）を発話として返す。
    /// 途中の呼び出しは引用や例示でありうるので、復元しない。受ける形は <c>NAME {…}</c>、<c>NAME(kwargs)</c>、
    /// <c>{"name":…,"arguments":…}</c>、タグで包んだ形、<c>{…}</c> の直後に道具名を置いた形。
    /// 括弧の無い裸の道具名は、呼び出しとみなさない。
    /// </summary>
    public static (IReadOnlyList<LlmToolCall> Calls, string Remainder) TryParseTail(string? content, IEnumerable<string> knownToolNames,
        IReadOnlyList<ToolArgShape>? argShapes = null)
    {
        var calls = new List<LlmToolCall>();
        if (string.IsNullOrWhiteSpace(content))
            return (calls, content ?? "");
        var known = new KnownTools(knownToolNames, argShapes);
        if (known.Count == 0)
            return (calls, content);

        // 上限を超える数は、道具の列でなく反復した壊れた出力とみなし、何も復元しない（剥がしが二乗時間になるのも防ぐ）。
        const int maxTailCalls = 4;
        var rem = content;
        while (true)
        {
            var step = TryStripOneTailCall(rem, known);
            if (step is null)
                break;
            calls.InsertRange(0, step.Value.Calls);
            if (calls.Count > maxTailCalls)
                return ([], content);
            rem = TrimToolDecorationEnd(step.Value.Remainder);
        }
        for (var i = 0; i < calls.Count; i++)
            calls[i] = calls[i] with { Id = $"text_{i}" };
        return (calls, rem);
    }

    /// <summary>
    /// 本文の先頭に置かれた呼び出し（``` フェンスで包んでもよい <c>tool_calls</c> などの JSON 全体、
    /// または装飾つきの <c>🔧 NAME {…}</c>／<c>🔧 NAME(…)</c>）を剥がして復元し、残りを発話として返す。
    /// 装飾の無い <c>NAME {…}</c> は、例示でありうるので受けない。
    /// </summary>
    public static (IReadOnlyList<LlmToolCall> Calls, string Remainder) TryParseHeadEnvelope(string? content, IEnumerable<string> knownToolNames,
        IReadOnlyList<ToolArgShape>? argShapes = null)
    {
        var none = (Array.Empty<LlmToolCall>() as IReadOnlyList<LlmToolCall>, content ?? "");
        if (string.IsNullOrWhiteSpace(content))
            return none;
        var known = new KnownTools(knownToolNames, argShapes);
        if (known.Count == 0)
            return none;

        var p = 0;
        while (p < content.Length && char.IsWhiteSpace(content[p]))
            p++;

        // ここではフェンスの言語タグを問わない。中身が呼び出しの JSON なら、```json でも例示でなく出し損ねた呼び出し。
        if (content.AsSpan(p).StartsWith("```"))
        {
            var innerStart = FenceBodyStart(content, p);
            // 閉じの候補は、行頭の ``` と開き行と同じ行の ``` を近い順に試す（引数の中の ``` で千切れないようにする）。
            var closes = LineStartFences(content, innerStart).ToList();
            var lineEndForClose = content.IndexOf('\n', innerStart);
            var sameLineClose = content.IndexOf("```", innerStart, StringComparison.Ordinal);
            if (sameLineClose >= 0 && (lineEndForClose < 0 || sameLineClose < lineEndForClose))
                closes.Add(sameLineClose);
            closes = closes.Distinct().OrderBy(x => x).ToList();
            foreach (var close in closes)
            {
                if (ParseEnvelopeText(content[innerStart..close], known, out var consumedInner) is not { } fencedCalls)
                    continue;
                var inFence = content[(innerStart + consumedInner)..close].Trim();
                var after = content[(close + 3)..].TrimStart();
                return (fencedCalls, JoinSpeech(inFence, after));
            }
            return none;
        }

        if (ParseEnvelopeText(content[p..], known, out var consumed) is { } calls)
            return (calls, content[(p + consumed)..].TrimStart());

        // 道具の表示形（装飾と名前と引数）をモデルが写して書く形。装飾が無ければ受けない。
        var afterDecoration = SkipToolDecoration(content, p);
        if (afterDecoration == p)
            return none;
        p = afterDecoration;
        var nameEnd2 = p;
        while (nameEnd2 < content.Length && IsAsciiIdentChar(content[nameEnd2]))
            nameEnd2++;
        if (nameEnd2 > p && known.Contains(content[p..nameEnd2]))
        {
            var q = nameEnd2;
            while (q < content.Length && (content[q] == ' ' || content[q] == '\t'))
                q++;
            if (q < content.Length && content[q] == '{' && MatchBracket(content, q) is int close && close >= 0)
            {
                var raw = content[q..(close + 1)];
                var args = RepairArgsJson(raw);
                // 中身があるのに {} へ落ちたのは、引数でなく波括弧つきの散文。
                var innerEmpty = raw.Length <= 2 || string.IsNullOrWhiteSpace(raw[1..^1]);
                if (IsParseableJson(args) && (args.Trim() != "{}" || innerEmpty) && AtLineEnd(content, close + 1))
                    return ([new LlmToolCall("text_0", ToolNameMatch.Canonical(known, content[p..nameEnd2]), args)], content[(close + 1)..].TrimStart());
            }
            else if (q < content.Length && content[q] == '(' && MatchBracket(content, q) is int pclose && pclose >= 0
                && KwargsToJson(content[(q + 1)..pclose]) is { } kwargs && AtLineEnd(content, pclose + 1))
            {
                return ([new LlmToolCall("text_0", ToolNameMatch.Canonical(known, content[p..nameEnd2]), kwargs)], content[(pclose + 1)..].TrimStart());
            }
        }
        return none;
    }

    /// <summary><paramref name="pos"/> から行末まで空白しか無いか。</summary>
    private static bool AtLineEnd(string content, int pos)
    {
        for (var i = pos; i < content.Length && content[i] != '\n'; i++)
        {
            if (!char.IsWhiteSpace(content[i]))
                return false;
        }
        return true;
    }

    /// <summary>
    /// <c>&lt;NAME attr="v"/&gt;</c> を復元する（属性が引数）。既知の道具名でなければ null（普通のマークアップは拾わない）。
    /// </summary>
    private static LlmToolCall? TryParseSelfClosingTag(string tag, HashSet<string> known)
    {
        if (tag.Length < 4 || tag[0] != '<' || !tag.EndsWith("/>", StringComparison.Ordinal))
            return null;
        var i = SelfClosingNameEnd(tag, 1, known);
        var name = tag[1..i];
        if (name.Length == 0 || !known.Contains(name))
            return null;
        var attrs = tag[i..^2];
        if (attrs.Length > 0 && !char.IsWhiteSpace(attrs[0]))
            return null;
        return XmlAttrsToJson(attrs) is { } json ? new LlmToolCall("text_tail", ToolNameMatch.Canonical(known, name), json) : null;
    }

    /// <summary>自己終了タグの名前の終端（排他）。ハイフンを含む綴りが既知の名前に一致するなら、そこまで伸ばす。</summary>
    private static int SelfClosingNameEnd(string text, int start, HashSet<string>? known)
    {
        var j = start;
        while (j < text.Length && IsAsciiIdentChar(text[j]))
            j++;
        if (known is null || j >= text.Length || text[j] != '-')
            return j;
        var k = j;
        while (k < text.Length && (IsAsciiIdentChar(text[k]) || text[k] == '-'))
            k++;
        return known.Contains(text[start..k]) ? k : j;
    }

    /// <summary>属性の列（<c>a="1" b='x'</c>）を引数の JSON にする。読めない断片があれば null。</summary>
    private static string? XmlAttrsToJson(string attrs)
    {
        var sb = new System.Text.StringBuilder("{");
        var pos = 0;
        var first = true;
        while (true)
        {
            while (pos < attrs.Length && char.IsWhiteSpace(attrs[pos]))
                pos++;
            if (pos >= attrs.Length)
                break;
            var keyStart = pos;
            while (pos < attrs.Length && IsAsciiIdentChar(attrs[pos]))
                pos++;
            if (pos == keyStart)
                return null;
            var key = attrs[keyStart..pos];
            while (pos < attrs.Length && char.IsWhiteSpace(attrs[pos]))
                pos++;
            if (pos >= attrs.Length || attrs[pos] != '=')
                return null;
            pos++;
            while (pos < attrs.Length && char.IsWhiteSpace(attrs[pos]))
                pos++;
            if (pos >= attrs.Length || (attrs[pos] != '"' && attrs[pos] != '\''))
                return null;
            var quote = attrs[pos++];
            var valStart = pos;
            while (pos < attrs.Length && attrs[pos] != quote)
                pos++;
            if (pos >= attrs.Length)
                return null;
            var raw = attrs[valStart..pos];
            pos++;
            if (!first)
                sb.Append(',');
            first = false;
            sb.Append(JsonSerializer.Serialize(key, RelaxedJson)).Append(':').Append(ScalarToJson(raw));
        }
        var json = sb.Append('}').ToString();
        return IsParseableJson(json) ? json : null;
    }

    /// <summary>引数の JSON では日本語をエスケープしない（表示と記録で読めるようにする）。</summary>
    private static readonly JsonSerializerOptions RelaxedJson =
        new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>属性の値を JSON にする（数値・真偽値・null はそのまま、他は文字列）。</summary>
    private static string ScalarToJson(string raw)
    {
        var t = raw.Trim();
        if (t.Length > 0)
        {
            if (double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                return t;
            if (t.Equals("true", StringComparison.OrdinalIgnoreCase))
                return "true";
            if (t.Equals("false", StringComparison.OrdinalIgnoreCase))
                return "false";
            if (t.Equals("null", StringComparison.OrdinalIgnoreCase) || t == "None")
                return "null";
        }
        return JsonSerializer.Serialize(raw, RelaxedJson);
    }

    /// <summary>
    /// 自己終了タグ <c>&lt;NAME …/&gt;</c> の範囲を順に返す。名前は道具名らしい識別子なら既知かを問わない。
    /// <paramref name="known"/> を渡すと、ハイフンの綴りも既知の名前に一致するときは受ける
    /// （名前を問わないままハイフンへ広げると、普通のマークアップを拾う）。
    /// </summary>
    private static IEnumerable<(int Start, int End)> EnumerateSelfClosingTagSpans(string text, HashSet<string>? known = null)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '<')
                continue;
            var j = SelfClosingNameEnd(text, i + 1, known);
            if (!LooksLikeToolName(text[(i + 1)..j]) && !(known is not null && known.Contains(text[(i + 1)..j])))
                continue;
            if (j < text.Length && !char.IsWhiteSpace(text[j]) && text[j] != '/')
                continue;
            var close = text.IndexOf("/>", j, StringComparison.Ordinal);
            if (close < 0)
                continue;
            if (text.AsSpan(j, close - j).Contains('<'))
                continue;
            yield return (i, close + 2);
            i = close + 1;
        }
    }

    /// <summary>本文に、自己終了タグの形の呼び出しがあるか（名前は問わない）。</summary>
    public static bool ContainsSelfClosingToolTag(string? content) =>
        !string.IsNullOrWhiteSpace(content) && EnumerateSelfClosingTagSpans(content).Any();

    /// <summary>名前を問わない検出に加えて、ハイフン綴りの既知の名前（<c>&lt;clock-out/&gt;</c>）も拾う。</summary>
    public static bool ContainsSelfClosingToolTag(string? content, IEnumerable<string> knownToolNames) =>
        !string.IsNullOrWhiteSpace(content)
        && EnumerateSelfClosingTagSpans(content, new HashSet<string>(knownToolNames, ToolNameMatch.Comparer)).Any();

    /// <summary>道具の呼び出しの表示に付く装飾の絵文字。ほかの絵文字は含めない。</summary>
    private static readonly string[] ToolDecorations = ["🔧", "🛠️", "🛠", "⚙️", "⚙"];

    /// <summary><paramref name="pos"/> から装飾（と空白）を読み飛ばした位置を返す（装飾は2個まで）。</summary>
    private static int SkipToolDecoration(string content, int pos)
    {
        var p = pos;
        for (var n = 0; n < 2; n++)
        {
            while (p < content.Length && (content[p] == ' ' || content[p] == '\t'))
                p++;
            var hit = ToolDecorations.FirstOrDefault(d => content.AsSpan(p).StartsWith(d));
            if (hit is null)
                break;
            p += hit.Length;
        }
        while (p < content.Length && (content[p] == ' ' || content[p] == '\t'))
            p++;
        return p;
    }

    /// <summary>末尾の装飾（と前後の空白）を落とす。</summary>
    private static string TrimToolDecorationEnd(string s)
    {
        var t = s.TrimEnd();
        for (var n = 0; n < 2; n++)
        {
            var hit = ToolDecorations.FirstOrDefault(d => t.EndsWith(d, StringComparison.Ordinal));
            if (hit is null)
                break;
            t = t[..^hit.Length].TrimEnd();
        }
        return t;
    }

    /// <summary>JSON として読めるか。</summary>
    private static bool IsParseableJson(string json)
    {
        try
        {
            using var _ = JsonDocument.Parse(json);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>開きフェンスの情報文字列を読み飛ばした、中身の開始位置。改行が無い1行のフェンスは、最初の <c>{</c>／<c>[</c> から。</summary>
    private static int FenceBodyStart(string content, int fenceStart)
    {
        var i = fenceStart + 3;
        while (i < content.Length && content[i] != '\n' && content[i] != '{' && content[i] != '[')
            i++;
        return i < content.Length && content[i] == '\n' ? i + 1 : i;
    }

    /// <summary><paramref name="from"/> 以降の、行頭にある ``` の位置を順に返す（引数の中の ``` をフェンスと取り違えない）。</summary>
    private static IEnumerable<int> LineStartFences(string content, int from, int? before = null)
    {
        var limit = before ?? content.Length;
        for (var i = from; i + 3 <= limit; i++)
        {
            if ((i == 0 || content[i - 1] == '\n') && content[i] == '`' && content[i + 1] == '`' && content[i + 2] == '`')
                yield return i;
        }
    }

    /// <summary>呼び出しの前後に残った発話を1本につなぐ。</summary>
    private static string JoinSpeech(string first, string second)
    {
        var a = first.Trim();
        var b = second.Trim();
        return a.Length == 0 ? b : b.Length == 0 ? a : a + "\n" + b;
    }

    /// <summary>
    /// テキストの先頭が呼び出しの JSON なら復元する。受ける形は <c>{…}</c>、<c>[…]</c>、
    /// 波括弧で囲まない <c>tool_calls: [ … ]</c>（JSON として不正だが意図は明らか）。
    /// <paramref name="consumed"/> は読んだ終端（排他）。
    /// </summary>
    private static IReadOnlyList<LlmToolCall>? ParseEnvelopeText(string text, HashSet<string> known, out int consumed)
    {
        consumed = text.Length;
        var p = 0;
        while (p < text.Length && char.IsWhiteSpace(text[p]))
            p++;
        if (p >= text.Length)
            return null;

        if (text[p] is '{' or '[')
        {
            var close = MatchBracket(text, p);
            if (close < 0)
                return null;
            consumed = close + 1;
            return ParseEnvelope(text[p..consumed], known);
        }

        if (TryLooseToolCallsArray(text, p, out var json, out var end))
        {
            consumed = end;
            return ParseEnvelope(json, known);
        }
        return null;
    }

    /// <summary>波括弧で囲まない <c>tool_calls: [ … ]</c> を読み、<c>{"tool_calls":…}</c> に包んだ JSON を返す。</summary>
    private static bool TryLooseToolCallsArray(string s, int pos, out string json, out int endExclusive)
    {
        json = "";
        endExclusive = pos;
        if (LooseToolCallsKeyEndsAt(s, pos) is not int arrayOpen)
            return false;
        var close = MatchBracket(s, arrayOpen);
        if (close < 0)
            return false;
        json = "{\"tool_calls\":" + s[arrayOpen..(close + 1)] + "}";
        endExclusive = close + 1;
        return true;
    }

    /// <summary>開き括弧に対応する閉じの位置（引用符の中は数えない）。無ければ -1。</summary>
    private static int MatchBracket(string s, int openIdx)
    {
        var open = s[openIdx];
        var close = open switch { '(' => ')', '[' => ']', '{' => '}', _ => '\0' };
        if (close == '\0')
            return -1;
        var depth = 0;
        var quote = '\0';
        var escape = false;
        for (var i = openIdx; i < s.Length; i++)
        {
            var c = s[i];
            if (quote != '\0')
            {
                if (escape)
                    escape = false;
                else if (c == '\\')
                    escape = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c is '"' or '\'')
            {
                quote = c;
                continue;
            }
            if (c == open)
                depth++;
            else if (c == close && --depth == 0)
                return i;
        }
        return -1;
    }

    /// <summary>JSON が既知の道具を名指す呼び出しなら、復元して返す（そうでなければ null）。</summary>
    private static IReadOnlyList<LlmToolCall>? ParseEnvelope(string json, HashSet<string> known)
    {
        var calls = new List<LlmToolCall>();
        if (!TryNameArgs(json.Trim(), known, calls) || calls.Count == 0)
            return null;
        for (var i = 0; i < calls.Count; i++)
            calls[i] = calls[i] with { Id = $"text_{i}" };
        return calls;
    }

    /// <summary>末尾の呼び出しを1つ（配列や包みは一括で）剥がす。剥がせなければ null。</summary>
    private static (IReadOnlyList<LlmToolCall> Calls, string Remainder)? TryStripOneTailCall(string content, HashSet<string> known)
    {
        var end = content.Length;
        while (end > 0 && char.IsWhiteSpace(content[end - 1]))
            end--;
        if (end == 0)
            return null;
        var last = content[end - 1];

        // ``` フェンスで閉じる末尾。開きは行頭の ``` を近い順に試す（引数の中の ``` を開きと取り違えない）。
        if (last == '`' && end >= 6 && content.AsSpan(end - 3, 3) is "```")
        {
            foreach (var openFence in LineStartFences(content, 0, end - 3).Reverse())
            {
                var innerStart = content.IndexOf('\n', openFence);
                if (innerStart < 0 || innerStart >= end - 3)
                    continue;
                if (ParseEnvelopeText(content[(innerStart + 1)..(end - 3)], known, out var consumedInner) is not { } fencedCalls)
                    continue;
                var inFence = content[(innerStart + 1 + consumedInner)..(end - 3)].Trim();
                return (fencedCalls, JoinSpeech(content[..openFence], inFence));
            }
            return null;
        }

        // 自己終了タグ。
        if (last == '>' && end >= 4 && content[end - 2] == '/')
        {
            var open = content.LastIndexOf('<', end - 1);
            if (open < 0 || InDocumentationFence(content, open))
                return null;
            if (TryParseSelfClosingTag(content[open..end], known) is not { } tagCall)
                return null;
            return ([tagCall], content[..open]);
        }

        // <tool_calls>[…]</tool_calls>。中身は一括で読み、余りがあれば復元しない（一部だけ剥がさない）。
        const string openTagPlural = "<tool_calls>";
        const string closeTagPlural = "</tool_calls>";
        if (last == '>' && end >= closeTagPlural.Length
            && string.Compare(content, end - closeTagPlural.Length, closeTagPlural, 0, closeTagPlural.Length, StringComparison.OrdinalIgnoreCase) == 0)
        {
            // 開きタグは後ろから順に試す（引数の文字列の中に、開きタグの字面がありうる）。
            var innerEndP = end - closeTagPlural.Length;
            for (var openIdxP = innerEndP > 0 ? content.LastIndexOf(openTagPlural, innerEndP - 1, StringComparison.OrdinalIgnoreCase) : -1;
                 openIdxP >= 0;
                 openIdxP = openIdxP > 0 ? content.LastIndexOf(openTagPlural, openIdxP - 1, StringComparison.OrdinalIgnoreCase) : -1)
            {
                if (InDocumentationFence(content, openIdxP))
                    continue;
                var innerP = content[(openIdxP + openTagPlural.Length)..innerEndP];
                if (ParseEnvelopeText(innerP, known, out var consumedP) is { } pluralCalls
                    && string.IsNullOrWhiteSpace(innerP[consumedP..]))
                    return (pluralCalls, content[..openIdxP]);
            }
            return null;
        }

        // <tool_call>{…}</tool_call>。
        const string openTag = "<tool_call>";
        const string closeTag = "</tool_call>";
        if (last == '>' && end >= closeTag.Length
            && string.Compare(content, end - closeTag.Length, closeTag, 0, closeTag.Length, StringComparison.OrdinalIgnoreCase) == 0)
        {
            var openIdx = content.LastIndexOf(openTag, end - closeTag.Length, StringComparison.OrdinalIgnoreCase);
            if (openIdx < 0 || InDocumentationFence(content, openIdx))
                return null;
            var inner = content[(openIdx + openTag.Length)..(end - closeTag.Length)];
            var tmp = new List<LlmToolCall>();
            foreach (var json in EnumerateJsonObjects(inner))
                if (TryNameArgs(json, known, tmp))
                    break;
            return tmp.Count > 0 ? (tmp, content[..openIdx]) : null;
        }

        // 末尾が JSON のオブジェクト：{"name":…} か NAME {…}。
        if (last == '}')
        {
            if (LastJsonObjectEndingAt(content, end) is not (int objStart, int objEnd))
                return null;
            if (InDocumentationFence(content, objStart))
                return null;
            var objText = content[objStart..objEnd];
            var nameStart = ScanKnownNameBefore(content, objStart, known);
            var envelope = new List<LlmToolCall>();
            if (TryNameArgs(objText, known, envelope))
                // NAME {"name":…} は、どちらの呼び出しか決められないので実行しない。
                return nameStart >= 0 ? null : (envelope, content[..objStart]);
            if (nameStart >= 0)
                return ([new LlmToolCall("text_tail", ToolNameMatch.Canonical(known, content[nameStart..NameEnd(content, nameStart)]), RepairArgsJson(objText))],
                    content[..nameStart]);
            return null;
        }

        // name(kwargs)。空の括弧は、叙述と区別できないので対象外。
        if (last == ')')
        {
            foreach (var name in known)
            {
                foreach (var (nameStart, parenIdx) in EnumerateNameParens(content, name))
                {
                    var inner = ExtractBalancedParens(content, parenIdx, out var closeIdx);
                    if (closeIdx != end - 1 || inner is null || string.IsNullOrWhiteSpace(inner))
                        continue;
                    if (InDocumentationFence(content, nameStart))
                        return null;
                    var json = KwargsToJson(inner);
                    if (json is null)
                        // 呼び出しらしいのに引数が読めない。
                        return null;
                    return ([new LlmToolCall("text_tail", name, json)], content[..nameStart]);
                }
            }
            return null;
        }

        // {…} の直後に道具名を置いた形（引数が先）。
        if (IsAsciiIdentChar(last))
        {
            var wordStart = end;
            while (wordStart > 0 && IsAsciiIdentChar(content[wordStart - 1]))
                wordStart--;
            if (wordStart > 0 && (char.IsLetterOrDigit(content[wordStart - 1]) || content[wordStart - 1] == '_'))
                return null;
            var word = content[wordStart..end];
            if (!known.Contains(word))
                return null;
            var p = wordStart;
            while (p > 0 && char.IsWhiteSpace(content[p - 1]))
                p--;
            if (p == 0 || content[p - 1] != '}')
                return null;
            if (LastJsonObjectEndingAt(content, p) is not (int objStart, int objEnd))
                return null;
            if (ScanKnownNameBefore(content, objStart, known) >= 0)
                return null;
            if (InDocumentationFence(content, objStart))
                return null;
            return ([new LlmToolCall("text_tail", ToolNameMatch.Canonical(known, word), RepairArgsJson(content[objStart..objEnd]))], content[..objStart]);
        }

        return null;
    }

    /// <summary>
    /// 本文に、<c>{…}</c> の直後に既知の道具名を置いた形があるか。復元は末尾だけなので、途中にあるものは
    /// これで見つけて、生の引数を配達せずに言い直しを促す。
    /// </summary>
    public static bool ContainsMirrorCall(string? content, IEnumerable<string> knownToolNames)
    {
        if (string.IsNullOrWhiteSpace(content))
            return false;
        var known = new HashSet<string>(knownToolNames, ToolNameMatch.Comparer);
        if (known.Count == 0)
            return false;
        foreach (var (_, objEnd) in EnumerateJsonObjectSpans(content))
        {
            var p = objEnd;
            while (p < content.Length && char.IsWhiteSpace(content[p]))
                p++;
            var wordStart = p;
            while (p < content.Length && IsAsciiIdentChar(content[p]))
                p++;
            if (p == wordStart)
                continue;
            if (p < content.Length && (char.IsLetterOrDigit(content[p]) || content[p] == '_'))
                continue;
            if (known.Contains(content[wordStart..p]))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 本文が丸ごと呼び出しの形か（<c>NAME{…}</c>、<c>NAME(…)</c>、<c>{…}NAME</c>、呼び出しの JSON、自己終了タグ）。
    /// 道具名が既知かは問わない（綴り違い1文字で、ほかの検出をすり抜けるため）。そのかわり本文全体がその形であることを
    /// 求めるので、散文は巻き添えにしない。
    /// </summary>
    public static bool IsBareCallShaped(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return false;
        var s = content.Trim();
        s = s[SkipToolDecoration(s, 0)..].TrimStart();
        if (s.Length == 0)
            return false;

        if (s.Length >= 4 && s[0] == '<' && s.EndsWith("/>", StringComparison.Ordinal))
        {
            var k = 1;
            while (k < s.Length && IsAsciiIdentChar(s[k]))
                k++;
            if (LooksLikeToolName(s[1..k]) && (k == s.Length - 2 || char.IsWhiteSpace(s[k])))
                return true;
        }

        // 丸ごと包んだフェンス・タグ・括弧は剥がして、中身で判定する。
        var body = (StripWholeFence(s) ?? s).Trim();
        body = (StripWholeTagWrapper(body) ?? body).Trim();
        body = (StripWholeBracketWrapper(body) ?? body).Trim();
        if (LooksLikeWholeEnvelope(body))
            return true;

        var nameEnd = 0;
        while (nameEnd < s.Length && IsAsciiIdentChar(s[nameEnd]))
            nameEnd++;
        if (LooksLikeToolName(s[..nameEnd]))
        {
            var p = nameEnd;
            while (p < s.Length && (s[p] == ' ' || s[p] == '\t'))
                p++;
            if (p < s.Length && s[p] == '(')
            {
                var inner = ExtractBalancedParens(s, p, out var closeIdx);
                if (!string.IsNullOrWhiteSpace(inner) && closeIdx == s.Length - 1)
                    return true;
            }
            if (p < s.Length && s[p] == '{')
            {
                // {reason:"…"} のように JSON として不正なこともあるので、波括弧の釣り合いだけで見る。
                foreach (var (start, end) in EnumerateJsonObjectSpans(s))
                {
                    if (start != p)
                        continue;
                    if (end == s.Length && !string.IsNullOrWhiteSpace(s[(start + 1)..(end - 1)]))
                        return true;
                    break;
                }
            }
        }

        var wordStart = s.Length;
        while (wordStart > 0 && IsAsciiIdentChar(s[wordStart - 1]))
            wordStart--;
        if (wordStart < s.Length && LooksLikeToolName(s[wordStart..]))
        {
            var q = wordStart;
            while (q > 0 && char.IsWhiteSpace(s[q - 1]))
                q--;
            if (q > 0 && s[q - 1] == '}' && LastJsonObjectEndingAt(s, q) is (0, _))
                return true;
        }

        return false;
    }

    /// <summary>本文全体がツール呼び出しのタグ対で包まれていれば、中身を返す。</summary>
    private static string? StripWholeTagWrapper(string s)
    {
        foreach (var (open, close) in new[] { ("<tool_calls>", "</tool_calls>"), ("<tool_call>", "</tool_call>") })
        {
            if (s.Length > open.Length + close.Length
                && s.StartsWith(open, StringComparison.OrdinalIgnoreCase)
                && s.EndsWith(close, StringComparison.OrdinalIgnoreCase))
                return s[open.Length..^close.Length];
        }
        return null;
    }

    /// <summary>本文全体を包む括弧の対を剥がす（<c>(tool_calls: […])</c> のような書き方がある）。</summary>
    private static string? StripWholeBracketWrapper(string s)
    {
        // 角括弧は包みでなく呼び出しの配列なので、剥がさない。
        foreach (var (open, close) in new[] { ('(', ')'), ('（', '）'), ('「', '」'), ('【', '】') })
        {
            if (s.Length > 2 && s[0] == open && s[^1] == close && MatchBracket(s, 0) is var m && (m < 0 || m == s.Length - 1))
                return s[1..^1];
        }
        return null;
    }

    /// <summary>本文全体が1つの ``` フェンスで包まれていれば、中身を返す。</summary>
    private static string? StripWholeFence(string s)
    {
        if (!s.StartsWith("```", StringComparison.Ordinal) || !s.EndsWith("```", StringComparison.Ordinal) || s.Length < 7)
            return null;
        var bodyStart = FenceBodyStart(s, 0);
        var close = s.LastIndexOf("```", StringComparison.Ordinal);
        return close >= bodyStart ? s[bodyStart..close] : null;
    }

    /// <summary>テキスト全体が呼び出しの JSON（いくつか続いてもよい）でできているか。名前は問わない。閉じ切らない塊は末尾まで続くとみなす。</summary>
    private static bool LooksLikeWholeEnvelope(string body)
    {
        if (body.Length == 0 || !ContainsToolCallEnvelope(body))
            return false;
        var pos = 0;
        var blocks = 0;
        while (true)
        {
            while (pos < body.Length && char.IsWhiteSpace(body[pos]))
                pos++;
            if (pos >= body.Length)
                return blocks > 0;
            int next;
            if (body[pos] is '{' or '[')
            {
                var close = MatchBracket(body, pos);
                if (close < 0)
                    return true;
                next = close + 1;
            }
            else if (LooseToolCallsKeyEndsAt(body, pos) is int arrayOpen)
            {
                var close = MatchBracket(body, arrayOpen);
                if (close < 0)
                    return true;
                next = close + 1;
            }
            else
            {
                return blocks > 0 && IsOnlyClosers(body[pos..]);
            }
            blocks++;
            pos = next;
        }
    }

    /// <summary>残りが閉じ括弧・空白・``` だけか。</summary>
    private static bool IsOnlyClosers(string rest) =>
        rest.All(c => char.IsWhiteSpace(c) || c is '}' or ']' or ')' or '`');

    /// <summary><c>tool_calls:</c> の直後の <c>[</c> の位置（無ければ null）。配列が閉じているかは見ない。</summary>
    private static int? LooseToolCallsKeyEndsAt(string s, int pos)
    {
        const string key = "tool_calls";
        var p = pos;
        if (p < s.Length && s[p] == '"')
            p++;
        if (p + key.Length > s.Length || string.Compare(s, p, key, 0, key.Length, StringComparison.OrdinalIgnoreCase) != 0)
            return null;
        p += key.Length;
        if (p < s.Length && s[p] == '"')
            p++;
        while (p < s.Length && char.IsWhiteSpace(s[p]))
            p++;
        if (p >= s.Length || s[p] != ':')
            return null;
        p++;
        while (p < s.Length && char.IsWhiteSpace(s[p]))
            p++;
        return p < s.Length && s[p] == '[' ? p : null;
    }

    /// <summary>
    /// 本文に、呼び出しの JSON の体裁があるか。道具名は問わないので、架空の名前でも見つかる。
    /// <c>name</c>／<c>function</c> は普通のデータにも現れるので、引数のキーとの同居を求める。
    /// <c>tool_calls</c>／<c>tool_call</c>／<c>tool_name</c> は単独で足りる。
    /// 復元が名前のキーとして受ける綴り（<see cref="NameKeys"/>）は、ここでも同じ表を使う。
    /// </summary>
    public static bool ContainsToolCallEnvelope(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return false;
        var ambiguousName = false;
        var argsObject = false;
        foreach (var (key, value) in EnumerateKeyValues(content))
        {
            if (Same(key, ToolCallsKey) && value is KeyValueShape.Array or KeyValueShape.Object)
                return true;
            if (value == KeyValueShape.QuotedString)
            {
                foreach (var (spelling, unambiguous) in NameKeys)
                {
                    if (!Same(key, spelling))
                        continue;
                    if (unambiguous)
                        return true;
                    ambiguousName = true;
                }
            }
            if (value == KeyValueShape.Object)
            {
                foreach (var spelling in ArgsKeys)
                    if (Same(key, spelling))
                        argsObject = true;
            }
            if (ambiguousName && argsObject)
                return true;
        }
        return false;
    }

    /// <summary>
    /// 上の判定に加えて、名前のキーが表に無くても値が既知の道具名（またはそれに近い綴り）なら、体裁とみなす。
    /// </summary>
    public static bool ContainsToolCallEnvelope(string? content, IEnumerable<string> knownToolNames)
        => ContainsToolCallEnvelope(content, new HashSet<string>(knownToolNames, ToolNameMatch.Comparer));

    private static bool ContainsToolCallEnvelope(string? content, HashSet<string> known)
        => ContainsToolCallEnvelope(content) || HasKnownNameValue(content, known);

    /// <summary>
    /// 呼び出しにあたる階層のオブジェクトに、名前のキーが無く、値が道具名の文字列があるか。
    /// 包みの辿り方は復元（<see cref="TryFromElement"/>）と同じ。ネストしたデータの値は見ない。
    /// </summary>
    private static bool HasKnownNameValue(string? content, HashSet<string> known)
    {
        if (string.IsNullOrWhiteSpace(content) || known.Count == 0)
            return false;
        try
        {
            using var doc = JsonDocument.Parse(content.Trim());
            return Walk(doc.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }

        bool Walk(JsonElement el)
        {
            switch (el.ValueKind)
            {
                case JsonValueKind.Array:
                    foreach (var e in el.EnumerateArray())
                        if (Walk(e))
                            return true;
                    return false;
                case JsonValueKind.Object:
                    if (el.TryGetProperty(ToolCallsKey, out var tc) && tc.ValueKind == JsonValueKind.Array)
                        return Walk(tc);
                    if (el.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
                        return Walk(fn);
                    if (el.TryGetProperty("tool_call", out var tcObj) && tcObj.ValueKind == JsonValueKind.Object)
                        return Walk(tcObj);
                    foreach (var (key, _) in NameKeys)
                        if (el.TryGetProperty(key, out _))
                            return false;
                    // 検出は近い綴りまで広げる（実行は正規化して一致するときだけ）。
                    return FindNameishValue(el, known) is not null;
                default:
                    return false;
            }
        }
    }

    /// <summary>
    /// 名前を文字列で持つキーの綴り（優先順）。復元と検出が同じ表を使う。
    /// <c>Unambiguous</c> は、呼び出しの文脈にしか現れない綴り。
    /// </summary>
    internal static readonly (string Key, bool Unambiguous)[] NameKeys =
        [("name", false), ("tool_name", true), ("tool_call", true), ("function", false)];

    /// <summary>引数のキーの綴り（優先順）。</summary>
    internal static readonly string[] ArgsKeys = ["arguments", "parameters", "args"];

    /// <summary>自由記述の器のキー。値が道具名でも、名前とはみなさない（<c>{"body": "water"}</c> を呼び出しに読まない）。</summary>
    internal static readonly string[] ContentKeys = ["body", "text", "message", "content", "reason", "note", "summary"];

    /// <summary>呼び出しの配列を包むキー。</summary>
    internal const string ToolCallsKey = "tool_calls";

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>キーに続く値の形。</summary>
    private enum KeyValueShape
    {
        Other,
        QuotedString,
        Array,
        Object,
    }

    /// <summary>
    /// テキスト中の「キー: 値」を走査し、キーの全体と値の形を返す。区切り文字を列挙せず、キーを丸ごと読むので、
    /// <c>schema/tool_name</c> のような修飾つきのキーは一致しない。
    /// </summary>
    private static IEnumerable<(string Key, KeyValueShape Value)> EnumerateKeyValues(string text)
    {
        // 文字列の中のコロンをキーと読まないのは、JSON として読める塊だけ（説明文の中の tool_calls を拾わない）。
        // 読めない塊は、引用符の対応を当てにせず素で走査して、疑う側に倒す。
        if (IsParseableJson(text))
        {
            foreach (var kv in ScanRange(text, 0, text.Length, trackStrings: true))
                yield return kv;
            yield break;
        }

        var pos = 0;
        foreach (var (spanStart, spanEnd) in EnumerateBalancedSpans(text))
        {
            foreach (var kv in ScanRange(text, pos, spanStart, trackStrings: false))
                yield return kv;
            var wellFormed = IsParseableJson(text[spanStart..spanEnd]);
            foreach (var kv in ScanRange(text, spanStart, spanEnd, wellFormed))
                yield return kv;
            pos = spanEnd;
        }
        foreach (var kv in ScanRange(text, pos, text.Length, trackStrings: false))
            yield return kv;
    }

    /// <summary>
    /// 釣り合った <c>{…}</c>／<c>[…]</c> の範囲（文字列の区切りは <c>"</c> だけ）。閉じない開きの内側にある塊も返し、
    /// 対応の食い違う閉じがあれば、溜めた候補を捨てる。開き括弧ごとに走査し直さず、1回で処理する（二乗時間を避ける）。
    /// </summary>
    private static IEnumerable<(int Start, int End)> EnumerateBalancedSpans(string text)
    {
        var open = new Stack<(int Index, char Close, int PendingStart)>();
        var pending = new List<(int Start, int End)>();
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
                case '{':
                    open.Push((i, '}', pending.Count));
                    break;
                case '[':
                    open.Push((i, ']', pending.Count));
                    break;
                case '}':
                case ']':
                    if (open.Count == 0)
                        break;
                    if (open.Peek().Close != c)
                    {
                        open.Clear();
                        pending.Clear();
                        break;
                    }
                    var frame = open.Pop();
                    pending.RemoveRange(frame.PendingStart, pending.Count - frame.PendingStart);
                    if (open.Count == 0)
                        yield return (frame.Index, i + 1);
                    else
                        pending.Add((frame.Index, i + 1));
                    break;
            }
        }
        foreach (var span in pending)
            yield return span;
    }

    /// <summary>範囲内の「キー: 値」を走査する。<paramref name="trackStrings"/> が真なら、<c>"</c> の中のコロンを飛ばす。</summary>
    private static IEnumerable<(string Key, KeyValueShape Value)> ScanRange(string text, int start, int end, bool trackStrings)
    {
        var inString = false;
        var escape = false;
        for (var i = start; i < end; i++)
        {
            var c = text[i];
            if (trackStrings && inString)
            {
                if (escape)
                    escape = false;
                else if (c == '\\')
                    escape = true;
                else if (c == '"')
                    inString = false;
                continue;
            }
            if (trackStrings && c == '"')
            {
                inString = true;
                continue;
            }
            if (c != ':')
                continue;
            if (KeyTokenBefore(text, i) is { Length: > 0 } key)
                yield return (key, ValueShapeAt(text, i + 1));
        }
    }

    /// <summary>コロンの直前のキー。引用符つきなら中身の全体、そうでなければ識別子の文字の最大の連なり。</summary>
    private static string? KeyTokenBefore(string text, int colon)
    {
        var i = colon - 1;
        while (i >= 0 && char.IsWhiteSpace(text[i]))
            i--;
        if (i < 0)
            return null;
        if (text[i] is '"' or '\'' or '`')
        {
            var quote = text[i];
            var open = OpeningQuoteBefore(text, i, quote);
            return open < 0 ? null : text[(open + 1)..i].Trim();
        }
        var last = i;
        while (i >= 0 && (char.IsAsciiLetterOrDigit(text[i]) || text[i] is '_' or '$'))
            i--;
        return i == last ? null : text[(i + 1)..(last + 1)];
    }

    /// <summary>閉じ引用符に対応する開き引用符の位置（エスケープした引用符は除く）。無ければ -1。</summary>
    private static int OpeningQuoteBefore(string text, int closeIdx, char quote)
    {
        for (var i = closeIdx - 1; i >= 0; i--)
        {
            if (text[i] != quote)
                continue;
            var backslashes = 0;
            for (var b = i - 1; b >= 0 && text[b] == '\\'; b--)
                backslashes++;
            if (backslashes % 2 == 0)
                return i;
        }
        return -1;
    }

    /// <summary><paramref name="from"/> 以降で最初に現れる値の形。空の文字列は QuotedString にしない。</summary>
    private static KeyValueShape ValueShapeAt(string text, int from)
    {
        var i = from;
        while (i < text.Length && char.IsWhiteSpace(text[i]))
            i++;
        if (i >= text.Length)
            return KeyValueShape.Other;
        switch (text[i])
        {
            case '[':
                return KeyValueShape.Array;
            case '{':
                return KeyValueShape.Object;
            case '"':
                var close = text.IndexOf('"', i + 1);
                return close > i + 1 ? KeyValueShape.QuotedString : KeyValueShape.Other;
            default:
                return KeyValueShape.Other;
        }
    }

    /// <summary>道具名らしい ASCII の識別子か（3文字以上で、`_` を含むか全部小文字）。</summary>
    private static bool LooksLikeToolName(string word) =>
        word.Length >= 3 && word.All(IsAsciiIdentChar) && word.Any(char.IsAsciiLetter)
        && (word.Contains('_') || word.All(c => !char.IsAsciiLetterUpper(c)));

    /// <summary>
    /// 本文の末尾が、道具名の無い引数らしい JSON で終わっているか。データの引用と取り違えないように、
    /// 全部のキーが snake_case の ASCII のオブジェクトに限る。言語タグ付きフェンスの中は対象外。
    /// </summary>
    public static bool HasArgsOnlyTailJson(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return false;
        var end = content.Length;
        while (end > 0 && char.IsWhiteSpace(content[end - 1]))
            end--;
        if (end == 0 || content[end - 1] != '}')
            return false;
        if (LastJsonObjectEndingAt(content, end) is not (int objStart, int objEnd))
            return false;
        if (InDocumentationFence(content, objStart))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(content[objStart..objEnd]);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            var any = false;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                any = true;
                if (!IsSnakeCaseKey(prop.Name))
                    return false;
            }
            return any;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>引数のキーの綴り（小文字で始まる snake_case の ASCII）か。</summary>
    private static bool IsSnakeCaseKey(string key)
    {
        if (key.Length == 0 || !char.IsAsciiLetterLower(key[0]))
            return false;
        foreach (var c in key)
            if (!char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '_')
                return false;
        return true;
    }

    /// <summary>道具名を構成できる文字（ASCII の英数字と _）か。</summary>
    private static bool IsAsciiIdentChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    /// <summary><paramref name="nameStart"/> から始まる識別子の終端（排他）。</summary>
    private static int NameEnd(string content, int nameStart)
    {
        var i = nameStart;
        while (i < content.Length && IsAsciiIdentChar(content[i]))
            i++;
        return i;
    }

    /// <summary><paramref name="pos"/> の直前（区切り文字を挟んでよい）にある既知の道具名の開始位置。無ければ -1。</summary>
    private static int ScanKnownNameBefore(string content, int pos, HashSet<string> known)
    {
        var p = pos;
        while (p > 0 && content[p - 1] is ' ' or '\t' or '\r' or '\n' or ':' or '>' or '=')
            p--;
        var wordEnd = p;
        while (p > 0 && IsAsciiIdentChar(content[p - 1]))
            p--;
        if (p == wordEnd)
            return -1;
        if (p > 0 && (char.IsLetterOrDigit(content[p - 1]) || content[p - 1] == '_'))
            return -1;
        return known.Contains(content[p..wordEnd]) ? p : -1;
    }

    /// <summary><paramref name="endExclusive"/> で終わるトップレベルの JSON オブジェクトの範囲。</summary>
    private static (int Start, int End)? LastJsonObjectEndingAt(string content, int endExclusive)
    {
        foreach (var (start, end) in EnumerateJsonObjectSpans(content))
            if (end == endExclusive)
                return (start, end);
        return null;
    }

    /// <summary><paramref name="pos"/> が、文書の例のフェンス（言語タグ付き）の中か。</summary>
    private static bool InDocumentationFence(string content, int pos) =>
        FenceInfoAt(content, pos) is { } info && !IsToolFence(info);

    /// <summary>
    /// 本文に、既知の道具名と空でない丸括弧の並びがあるか。<see cref="TryParse"/> が復元しなかったものも、
    /// 生のまま出す前に言い直しを促すため、広めに疑う。
    /// </summary>
    public static bool ContainsPseudoCall(string? content, IEnumerable<string> knownToolNames)
    {
        if (string.IsNullOrWhiteSpace(content))
            return false;
        foreach (var name in knownToolNames)
        {
            foreach (var (_, parenIdx) in EnumerateNameParens(content, name))
            {
                for (var i = parenIdx + 1; i < content.Length; i++)
                {
                    if (content[i] == ')')
                        break;
                    if (!char.IsWhiteSpace(content[i]))
                        return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// 呼び出しらしい断片を、行内の範囲の単位で抜き出す（言い直しを促すときの引用用。同じ行の散文は含めない）。
    /// 重複は畳み、5つまで、各200文字まで。
    /// </summary>
    public static IReadOnlyList<string> ExtractSuspectLines(string? content, IEnumerable<string> knownToolNames)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(content))
            return result;
        var names = knownToolNames as IReadOnlyCollection<string> ?? knownToolNames.ToList();
        var known = new HashSet<string>(names, ToolNameMatch.Comparer);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawLine in content.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            foreach (var (start, end) in EnumerateSuspectSpans(line, names, known))
            {
                var fragment = line[start..end].Trim();
                if (fragment.Length == 0 || !seen.Add(fragment))
                    continue;
                result.Add(TruncateLine(fragment, 200));
                if (result.Count >= 5)
                    return result;
            }
        }
        return result;
    }

    /// <summary>呼び出しらしい範囲を除いた残りに、散文があるか。</summary>
    public static bool HasProseBeyondSuspects(string? content, IEnumerable<string> knownToolNames)
    {
        if (string.IsNullOrWhiteSpace(content))
            return false;
        var names = knownToolNames as IReadOnlyCollection<string> ?? knownToolNames.ToList();
        var known = new HashSet<string>(names, ToolNameMatch.Comparer);
        foreach (var rawLine in content.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            var spans = EnumerateSuspectSpans(line, names, known);
            var pos = 0;
            foreach (var (start, end) in spans)
            {
                for (var i = pos; i < start; i++)
                    if (!char.IsWhiteSpace(line[i]))
                        return true;
                pos = Math.Max(pos, end);
            }
            for (var i = pos; i < line.Length; i++)
                if (!char.IsWhiteSpace(line[i]))
                    return true;
        }
        return false;
    }

    /// <summary>
    /// 1行の中の呼び出しらしい範囲（順に並べ、重なりはまとめる）：制御トークンなどの標識から行末まで、
    /// 自己終了タグ、既知の道具名と空でない丸括弧、既知の道具名と波括弧。
    /// </summary>
    private static List<(int Start, int End)> EnumerateSuspectSpans(string line, IReadOnlyCollection<string> knownToolNames, HashSet<string> known)
    {
        var spans = new List<(int Start, int End)>();

        var markerIdx = EarliestMarkerIndex(line);
        if (markerIdx >= 0)
            spans.Add((markerIdx, line.Length));

        foreach (var (start, end) in EnumerateSelfClosingTagSpans(line, known))
            spans.Add((start, end));

        foreach (var name in knownToolNames)
        {
            foreach (var (nameStart, parenIdx) in EnumerateNameParens(line, name))
            {
                var hasContent = false;
                for (var i = parenIdx + 1; i < line.Length; i++)
                {
                    if (line[i] == ')')
                        break;
                    if (!char.IsWhiteSpace(line[i]))
                    {
                        hasContent = true;
                        break;
                    }
                }
                if (!hasContent)
                    continue;
                var closeIdx = FindBalancedEnd(line, parenIdx, '(', ')');
                spans.Add((nameStart, closeIdx >= 0 ? closeIdx + 1 : line.Length));
            }

            foreach (var (nameStart, braceIdx) in EnumerateNameBraces(line, name))
            {
                var closeIdx = FindBalancedEnd(line, braceIdx, '{', '}');
                spans.Add((nameStart, closeIdx >= 0 ? closeIdx + 1 : line.Length));
            }
        }

        return MergeSpans(spans);
    }

    /// <summary>制御トークンや独自形式の標識のうち、行内で最も早い位置。無ければ -1。</summary>
    private static int EarliestMarkerIndex(string line)
    {
        var idx = -1;
        void Consider(int candidate)
        {
            if (candidate >= 0 && (idx < 0 || candidate < idx))
                idx = candidate;
        }
        Consider(line.IndexOf("<call", StringComparison.OrdinalIgnoreCase));
        Consider(line.IndexOf("<tool_call", StringComparison.OrdinalIgnoreCase));
        Consider(line.IndexOf("call:", StringComparison.OrdinalIgnoreCase));
        Consider(line.IndexOf("<|", StringComparison.Ordinal));
        return idx;
    }

    /// <summary>重なる範囲と接する範囲をまとめ、昇順にする。</summary>
    private static List<(int Start, int End)> MergeSpans(List<(int Start, int End)> spans)
    {
        if (spans.Count <= 1)
            return spans;
        spans.Sort((a, b) => a.Start.CompareTo(b.Start));
        var merged = new List<(int Start, int End)> { spans[0] };
        for (var i = 1; i < spans.Count; i++)
        {
            var last = merged[^1];
            var s = spans[i];
            if (s.Start <= last.End)
                merged[^1] = (last.Start, Math.Max(last.End, s.End));
            else
                merged.Add(s);
        }
        return merged;
    }

    /// <summary>開きに対応する閉じの位置（引用符の中は数えない）。無ければ -1。</summary>
    private static int FindBalancedEnd(string content, int openIdx, char open, char close)
    {
        var depth = 0;
        var quote = '\0';
        var escape = false;
        for (var i = openIdx; i < content.Length; i++)
        {
            var c = content[i];
            if (quote != '\0')
            {
                if (escape)
                    escape = false;
                else if (c == '\\')
                    escape = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c is '"' or '\'')
                quote = c;
            else if (c == open)
                depth++;
            else if (c == close)
            {
                depth--;
                if (depth == 0)
                    return i;
            }
        }
        return -1;
    }

    /// <summary>先頭 <paramref name="max"/> 文字で打ち切る（サロゲートペアは割らない）。</summary>
    private static string TruncateLine(string s, int max)
    {
        if (s.Length <= max)
            return s;
        var cut = max;
        if (char.IsLowSurrogate(s[cut]))
            cut--;
        return s[..cut] + "…";
    }

    /// <summary>
    /// <paramref name="name"/> の直後が <c>(</c> になる出現を全部返す。句読点の直後も拾う
    /// （実行の安全は、単独の行という条件が担う）。
    /// </summary>
    private static IEnumerable<(int NameStart, int ParenIdx)> EnumerateNameParens(string content, string name)
    {
        var i = 0;
        while ((i = content.IndexOf(name, i, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var boundaryBefore = i == 0 || !(char.IsLetterOrDigit(content[i - 1]) || content[i - 1] == '_');
            var j = i + name.Length;
            while (j < content.Length && content[j] is ' ' or '\t')
                j++;
            if (boundaryBefore && j < content.Length && content[j] == '(')
                yield return (i, j);
            i += name.Length;
        }
    }

    /// <summary><paramref name="pos"/> が ``` フェンスの中なら情報文字列（無ければ空）、外なら null。</summary>
    private static string? FenceInfoAt(string content, int pos)
    {
        string? info = null;
        var lineStart = 0;
        for (var i = 0; i <= content.Length; i++)
        {
            if (i != content.Length && content[i] != '\n')
                continue;
            if (lineStart > pos)
                break;
            var line = content[lineStart..i].TrimStart();
            if (line.StartsWith("```", StringComparison.Ordinal))
                info = info is null ? line[3..].Trim() : null;
            lineStart = i + 1;
        }
        return info;
    }

    /// <summary>実行してよいフェンスか（言語タグなし、または Gemma 系の <c>tool_code</c>）。</summary>
    private static bool IsToolFence(string fenceInfo) =>
        fenceInfo.Length == 0 || fenceInfo.Equals("tool_code", StringComparison.OrdinalIgnoreCase);

    /// <summary>呼び出しが単独の行か（前後が空白だけ）。文中の例示を実行しないための条件。</summary>
    private static bool IsStandaloneCall(string content, int nameStart, int closeIdx)
    {
        for (var i = nameStart - 1; i >= 0 && content[i] != '\n'; i--)
            if (!char.IsWhiteSpace(content[i]))
                return false;
        for (var i = closeIdx + 1; i < content.Length && content[i] != '\n'; i++)
            if (!char.IsWhiteSpace(content[i]))
                return false;
        return true;
    }

    /// <summary><c>(</c> から対応する <c>)</c> までの中身（無ければ null）。</summary>
    private static string? ExtractBalancedParens(string content, int openIdx, out int closeIdx)
    {
        closeIdx = MatchBracket(content, openIdx);
        return closeIdx < 0 ? null : content[(openIdx + 1)..closeIdx];
    }

    /// <summary>Python 風のキーワード引数を JSON のオブジェクトにする。1つでも読めなければ null。</summary>
    private static string? KwargsToJson(string inner)
    {
        var sb = new System.Text.StringBuilder("{");
        var pos = 0;
        var first = true;
        while (true)
        {
            SkipWs(inner, ref pos);
            if (pos >= inner.Length)
                break;
            var keyStart = pos;
            while (pos < inner.Length && (char.IsLetterOrDigit(inner[pos]) || inner[pos] == '_'))
                pos++;
            if (pos == keyStart)
                return null;
            var key = inner[keyStart..pos];
            SkipWs(inner, ref pos);
            if (pos >= inner.Length || inner[pos] != '=')
                return null;
            pos++;
            SkipWs(inner, ref pos);
            var value = ReadValue(inner, ref pos);
            if (value is null)
                return null;
            if (!first)
                sb.Append(',');
            first = false;
            sb.Append('"').Append(key).Append("\":").Append(value);
            SkipWs(inner, ref pos);
            if (pos >= inner.Length)
                break;
            if (inner[pos] != ',')
                return null;
            pos++;
        }
        if (first)
            return null;
        var json = sb.Append('}').ToString();
        try
        {
            using var _ = JsonDocument.Parse(json);
            return json;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>空白を読み飛ばす。</summary>
    private static void SkipWs(string s, ref int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos]))
            pos++;
    }

    /// <summary>引数の値を1つ読んで、JSON の表記で返す。</summary>
    private static string? ReadValue(string s, ref int pos)
    {
        if (pos >= s.Length)
            return null;
        var c = s[pos];
        if (c is '"' or '\'')
            return ReadQuotedString(s, ref pos, c);
        if (c is '[' or '{')
        {
            var raw = ReadBalanced(s, ref pos, c, c == '[' ? ']' : '}');
            // 中身の妥当性は、呼び出し元が JSON として読んで確かめる。
            return raw;
        }
        var start = pos;
        while (pos < s.Length && s[pos] is not ',' && !char.IsWhiteSpace(s[pos]))
            pos++;
        var token = s[start..pos];
        return token switch
        {
            "true" or "True" => "true",
            "false" or "False" => "false",
            "null" or "None" => "null",
            _ => double.TryParse(token, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)
                ? token
                : null,
        };
    }

    /// <summary>引用符つきの文字列を読んで、JSON の文字列にする（単引用符と生の制御文字にも対応）。</summary>
    private static string? ReadQuotedString(string s, ref int pos, char quote)
    {
        var sb = new System.Text.StringBuilder("\"");
        pos++;
        while (pos < s.Length)
        {
            var c = s[pos];
            if (c == '\\' && pos + 1 < s.Length)
            {
                var next = s[pos + 1];
                if (next == '\'')
                    sb.Append('\'');
                else
                    sb.Append('\\').Append(next);
                pos += 2;
                continue;
            }
            if (c == quote)
            {
                pos++;
                return sb.Append('"').ToString();
            }
            switch (c)
            {
                case '"':
                    sb.Append("\\\"");
                    break;
                case '\n':
                    sb.Append("\\n");
                    break;
                case '\r':
                    sb.Append("\\r");
                    break;
                case '\t':
                    sb.Append("\\t");
                    break;
                default:
                    sb.Append(c);
                    break;
            }
            pos++;
        }
        return null;
    }

    /// <summary>釣り合った括弧の塊を、そのまま読み出す。</summary>
    private static string? ReadBalanced(string s, ref int pos, char open, char close)
    {
        var start = pos;
        var depth = 0;
        var quote = '\0';
        var escape = false;
        for (; pos < s.Length; pos++)
        {
            var c = s[pos];
            if (quote != '\0')
            {
                if (escape)
                    escape = false;
                else if (c == '\\')
                    escape = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == open)
            {
                depth++;
            }
            else if (c == close)
            {
                depth--;
                if (depth == 0)
                {
                    pos++;
                    return s[start..pos];
                }
            }
        }
        return null;
    }

    /// <summary><paramref name="name"/> の直後が <c>{</c> になる最初の <c>{</c> の位置。無ければ -1。</summary>
    private static int FindNameBeforeBrace(string content, string name)
    {
        foreach (var (_, braceIdx) in EnumerateNameBraces(content, name))
            return braceIdx;
        return -1;
    }

    /// <summary><paramref name="name"/> の直後が <c>{</c> になる出現を全部返す。</summary>
    private static IEnumerable<(int NameStart, int BraceIdx)> EnumerateNameBraces(string content, string name)
    {
        var i = 0;
        while ((i = content.IndexOf(name, i, StringComparison.Ordinal)) >= 0)
        {
            // バッククオートも境界にする（引用した呼び出しも、検閲で見つけて扱えるようにする）。
            var boundaryBefore = i == 0 || content[i - 1] is '<' or ':' or '>' or '=' or '"' or '`' or ' ' or '\t' or '\r' or '\n';
            var j = i + name.Length;
            while (j < content.Length && content[j] is '>' or ':' or ' ' or '\t' or '\r' or '\n')
                j++;
            if (boundaryBefore && j < content.Length && content[j] == '{')
                yield return (i, j);
            i += name.Length;
        }
    }

    // <|"|> は、モデルが壊した引用符。
    [GeneratedRegex(@"<\|""\|>")]
    private static partial Regex MangledQuote();

    // 残りの制御トークンの断片と、呼び出しのタグ。
    [GeneratedRegex(@"<\|[^|>]*\|>|</?tool_call\|?>|</?call>")]
    private static partial Regex ControlNoise();

    // 引用符の無いキー。
    [GeneratedRegex(@"([{,]\s*)([A-Za-z_][A-Za-z0-9_]*)(\s*:)")]
    private static partial Regex BareKey();

    // キーが1つで、値が生のテキスト（{body:…}）。
    [GeneratedRegex(@"^\{\s*""?([A-Za-z_][A-Za-z0-9_]*)""?\s*:\s*(.*?)\s*\}\s*$", RegexOptions.Singleline)]
    private static partial Regex SingleKeyRawValue();

    // 値の中の「別のキーに見える形」（改行で区切ったものも含む）。
    [GeneratedRegex(@"[,{\n]\s*[""'`]?[A-Za-z_][A-Za-z0-9_]*[""'`]?\s*:")]
    private static partial Regex EmbeddedKeyLike();

    /// <summary>本文から抜いた引数の塊を JSON に直す。直せなければ {}。</summary>
    private static string RepairArgsJson(string raw)
    {
        var s = ControlNoise().Replace(MangledQuote().Replace(raw, "\""), "");
        try { using var _ = JsonDocument.Parse(s); return s; } catch (JsonException) { }
        var quoted = BareKey().Replace(s, m => $"{m.Groups[1].Value}\"{m.Groups[2].Value}\":");
        try { using var _ = JsonDocument.Parse(quoted); return quoted; } catch (JsonException) { }
        // 生のテキストの値は、キーが1つの形だけ受ける。別のキーに見える形があれば受けない
        // （{spot: A, minutes: 5} を1つの値と読み違えて実行しない）。
        if (SingleKeyRawValue().Match(s) is { Success: true } single
            && !EmbeddedKeyLike().IsMatch(single.Groups[2].Value))
        {
            var rawValue = single.Groups[2].Value;
            if (rawValue.Length >= 2
                && ((rawValue[0] == '"' && rawValue[^1] == '"') || (rawValue[0] == '\'' && rawValue[^1] == '\'')))
                rawValue = rawValue[1..^1];
            // 端に引用符が残る値と空の値は受けない（断片や空文字で実行しない）。
            var quoteAtBoundary = rawValue.Length > 0
                && (rawValue[0] is '"' or '\'' || rawValue[^1] is '"' or '\'');
            if (!quoteAtBoundary && !string.IsNullOrWhiteSpace(rawValue))
            {
                var candidate = $"{{\"{single.Groups[1].Value}\":{JsonSerializer.Serialize(rawValue, RelaxedJson)}}}";
                try { using var _ = JsonDocument.Parse(candidate); return candidate; } catch (JsonException) { }
            }
        }
        return "{}";
    }

    /// <summary>JSON が既知の道具の呼び出しなら <paramref name="calls"/> に追加する。</summary>
    private static bool TryNameArgs(string json, HashSet<string> known, List<LlmToolCall> calls)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return TryFromElement(doc.RootElement, known, calls);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// 要素から名前と引数を取り出して追加する。名前のキーの揺れ、<c>function</c>／<c>tool_call</c> のネスト、
    /// <c>tool_calls</c> の配列、配列そのものも辿る。
    /// </summary>
    private static bool TryFromElement(JsonElement root, HashSet<string> known, List<LlmToolCall> calls)
    {
        if (root.ValueKind == JsonValueKind.Array)
            return TryFromArray(root, known, calls);
        if (root.ValueKind != JsonValueKind.Object)
            return false;
        if (root.TryGetProperty("tool_calls", out var tcArr) && tcArr.ValueKind == JsonValueKind.Array)
            return TryFromArray(tcArr, known, calls);
        if (root.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
            return TryFromElement(fn, known, calls);
        if (root.TryGetProperty("tool_call", out var tcObj) && tcObj.ValueKind == JsonValueKind.Object)
            return TryFromElement(tcObj, known, calls);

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
        string? canonical;
        var byValue = false;
        if (nameKey is not null)
        {
            if (nameEl.ValueKind != JsonValueKind.String || nameEl.GetString() is not { } written
                || !known.TryGetValue(written, out canonical))
                return false;
        }
        // 表に無いキーでも、値が登録した道具名なら名前のキーとみなす。
        else if (FindNameByValue(root, known) is var (byValueKey, byValueName))
        {
            byValue = true;
            (nameKey, canonical) = (byValueKey, byValueName);
        }
        else
        {
            return false;
        }

        string? args = null;
        JsonElement? argsEl = null;
        foreach (var key in ArgsKeys)
        {
            if (root.TryGetProperty(key, out var a))
            {
                args = ArgsOf(a);
                argsEl = a;
                break;
            }
        }
        // 値で名前を取った呼び出しは、引数が形に合うときだけ実行する（値がたまたま道具名のデータを、呼び出しにしない）。
        if (byValue && !ArgsFitShape(known, canonical, ByValueArgKeys(root, nameKey, argsEl)))
            return false;
        // 引数のキーが無ければ、名前のキー以外を引数にする。
        args ??= FlattenedArgs(root, nameKey);
        calls.Add(new LlmToolCall($"text_{calls.Count}", canonical, args));
        return true;
    }

    /// <summary>
    /// 形が合わずに落ちた「値で名前を取った呼び出し」の、書かれたままの名前（無ければ null）。
    /// 名前と落ちた理由がずれないように、復元と同じ順で辿る。
    /// </summary>
    internal static string? ShapeRejectedName(string json, HashSet<string> known)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return ShapeRejectedName(doc.RootElement, known);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary><see cref="ShapeRejectedName(string, HashSet{string})"/> の要素版。</summary>
    private static string? ShapeRejectedName(JsonElement root, HashSet<string> known)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in root.EnumerateArray())
                if (ShapeRejectedName(el, known) is { } rejected)
                    return rejected;
            return null;
        }
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        if (root.TryGetProperty("tool_calls", out var tcArr) && tcArr.ValueKind == JsonValueKind.Array)
            return ShapeRejectedName(tcArr, known);
        if (root.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
            return ShapeRejectedName(fn, known);
        if (root.TryGetProperty("tool_call", out var tcObj) && tcObj.ValueKind == JsonValueKind.Object)
            return ShapeRejectedName(tcObj, known);
        foreach (var (key, _) in NameKeys)
            if (root.TryGetProperty(key, out _))
                return null;
        if (FindNameByValue(root, known) is not var (nameKey, canonical))
            return null;
        JsonElement? argsEl = null;
        foreach (var key in ArgsKeys)
        {
            if (root.TryGetProperty(key, out var a))
            {
                argsEl = a;
                break;
            }
        }
        if (ArgsFitShape(known, canonical, ByValueArgKeys(root, nameKey, argsEl)))
            return null;
        return root.GetProperty(nameKey).GetString() ?? canonical;
    }

    /// <summary>
    /// 値で名前を取った呼び出しの、引数のキーの集合。引数の器があればその中身、無ければ名前のキー以外。
    /// 器がオブジェクトでも JSON の文字列でもなければ null（<c>{}</c> に潰れて実行されないようにする）。
    /// </summary>
    private static HashSet<string>? ByValueArgKeys(JsonElement root, string nameKey, JsonElement? argsEl)
    {
        if (argsEl is not { } a)
            return FlattenedKeys(root, nameKey);
        return a.ValueKind switch
        {
            JsonValueKind.Object => KeysOf(a),
            JsonValueKind.String => ExplicitArgKeys(a.GetString() ?? ""),
            _ => null,
        };

        static HashSet<string> KeysOf(JsonElement obj)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prop in obj.EnumerateObject())
                keys.Add(prop.Name);
            return keys;
        }
    }

    /// <summary>キーの集合が道具の引数の形に合うか。台帳に無い道具は、キーが空のときだけ合う。</summary>
    private static bool ArgsFitShape(HashSet<string> known, string canonical, IReadOnlyCollection<string>? keys)
    {
        if (keys is null)
            return false;
        var shape = (known as KnownTools)?.ArgShapes?.FirstOrDefault(s => string.Equals(s.Name, canonical, StringComparison.Ordinal));
        if (shape is null)
            return keys.Count == 0;
        foreach (var r in shape.Required)
            if (!keys.Contains(r))
                return false;
        foreach (var k in keys)
            if (!shape.All.Contains(k))
                return false;
        return true;
    }

    /// <summary>値が道具名の文字列プロパティを探し、キーと正規の名前を返す。引数と自由記述の器は除く。</summary>
    private static (string Key, string Canonical)? FindNameByValue(JsonElement obj, HashSet<string> known)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.String)
                continue;
            if (Same(prop.Name, ToolCallsKey) || Array.Exists(ArgsKeys, k => Same(prop.Name, k))
                || Array.Exists(ContentKeys, k => Same(prop.Name, k)))
                continue;
            if (prop.Value.GetString() is { } value && known.TryGetValue(value, out var canonical))
                return (prop.Name, canonical);
        }
        return null;
    }

    /// <summary>検出用：値が道具名か、近い綴りの文字列プロパティを探して、書かれたままの値を返す。実行の判断には使わない。</summary>
    private static string? FindNameishValue(JsonElement obj, HashSet<string> known)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.String)
                continue;
            if (Same(prop.Name, ToolCallsKey) || Array.Exists(ArgsKeys, k => Same(prop.Name, k))
                || Array.Exists(ContentKeys, k => Same(prop.Name, k)))
                continue;
            if (prop.Value.GetString() is not { Length: > 0 } value)
                continue;
            if (known.Contains(value) || ToolNameMatch.Suggest(known, value).Count > 0)
                return value;
        }
        return null;
    }

    /// <summary>名前のキー以外のキーの集合。</summary>
    private static HashSet<string> FlattenedKeys(JsonElement obj, string nameKey)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in obj.EnumerateObject())
            if (prop.Name != nameKey)
                keys.Add(prop.Name);
        return keys;
    }

    /// <summary>引数の JSON 文字列のキーの集合。オブジェクトとして読めなければ null。</summary>
    private static HashSet<string>? ExplicitArgKeys(string argsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(argsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prop in doc.RootElement.EnumerateObject())
                keys.Add(prop.Name);
            return keys;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>名前のキー以外を、1つの引数のオブジェクトにまとめる。</summary>
    private static string FlattenedArgs(JsonElement obj, string nameKey)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            foreach (var prop in obj.EnumerateObject())
            {
                if (prop.Name == nameKey)
                    continue;
                prop.WriteTo(w);
            }
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>全要素が呼び出しとして読めたときだけ受ける。1つでも読めなければ、追加分を巻き戻す（一部だけ実行しない）。</summary>
    private static bool TryFromArray(JsonElement array, HashSet<string> known, List<LlmToolCall> calls)
    {
        var mark = calls.Count;
        var any = false;
        foreach (var el in array.EnumerateArray())
        {
            if (!TryFromElement(el, known, calls))
            {
                calls.RemoveRange(mark, calls.Count - mark);
                return false;
            }
            any = true;
        }
        return any;
    }

    /// <summary>引数の要素を JSON の文字列にする。</summary>
    private static string ArgsOf(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.GetRawText(),
        JsonValueKind.String => e.GetString() ?? "{}",
        _ => "{}",
    };

    /// <summary>トップレベルの <c>{…}</c> を順に返す（文字列の中の波括弧は数えない）。</summary>
    private static IEnumerable<string> EnumerateJsonObjects(string text)
    {
        foreach (var (start, end) in EnumerateJsonObjectSpans(text))
            yield return text[start..end];
    }

    /// <summary><see cref="EnumerateJsonObjects"/> の位置の版。</summary>
    private static IEnumerable<(int Start, int End)> EnumerateJsonObjectSpans(string text)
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
                    inString = true;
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
                            yield return (start, i + 1);
                    }
                    break;
            }
        }
    }
}

