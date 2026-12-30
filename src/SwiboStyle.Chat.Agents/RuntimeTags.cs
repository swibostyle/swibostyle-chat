using System.Text.RegularExpressions;

namespace SwiboStyle.Chat.Agents;

/// <summary>実行系が差し込む枠のタグ。他が書いた同じタグは剥がすか封じ、枠の偽装を防ぐ。</summary>
public static partial class RuntimeTags
{
    /// <summary>メモの写しの枠の開き。</summary>
    public const string MemoSnapshotOpen = "<memo-snapshot>";
    /// <summary>メモの写しの枠の閉じ。</summary>
    public const string MemoSnapshotClose = "</memo-snapshot>";

    /// <summary>状態の枠の開き。</summary>
    public const string SystemStatusOpen = "<system-status>";
    /// <summary>状態の枠の閉じ。</summary>
    public const string SystemStatusClose = "</system-status>";

    [GeneratedRegex(@"<\s*/?\s*(memo[-_ ]?snapshot|system[-_ ]?status)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex TagToken();

    /// <summary>
    /// タグだけを剥がし、中身は残す。
    /// 剥がした跡に新しいタグができることがあるので（タグの中にタグを挟んだ入力）、無くなるまで繰り返す。
    /// </summary>
    public static string Strip(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        while (TagToken().IsMatch(text))
            text = TagToken().Replace(text, "");
        return text;
    }

    /// <summary>タグを含むか。</summary>
    public static bool Contains(string? text) =>
        !string.IsNullOrEmpty(text) && TagToken().IsMatch(text);

    private const int MaxSealPasses = 8;

    /// <summary>
    /// タグで囲まれた区間を検閲フェンスに封じる。閉じが無ければ末尾まで封じる（同じ名前の入れ子は深さで数える）。
    /// 返す本文には、フェンスの外にタグが残らない。
    /// </summary>
    public static string SealForDelivery(string text)
    {
        if (string.IsNullOrEmpty(text) || !TagToken().IsMatch(text))
            return text;
        // 孤立した閉じタグを捨てた跡に、新しいタグができることがある。フェンスの外にタグが無くなるまで繰り返す。
        // 回数を使い切っても残るなら、全体を封じる（漏らすより隠しすぎる側に倒す）。
        var s = text;
        for (var pass = 0; pass < MaxSealPasses; pass++)
        {
            s = SealOnce(s);
            if (!HasTagOutsideFences(s))
                return s;
        }
        return CensoredFence.Wrap(s, FenceExec.Skipped);
    }

    private static bool HasTagOutsideFences(string text)
    {
        var pos = 0;
        foreach (var (start, end) in CensoredFence.FenceSpans(text))
        {
            if (start > pos && TagToken().Match(text, pos, start - pos).Success)
                return true;
            pos = end;
        }
        return pos < text.Length && TagToken().Match(text, pos, text.Length - pos).Success;
    }

    private static string SealOnce(string text)
    {
        // 既にあるフェンスの中には、フェンスを作らない。入れ子にすると外側の閉じを見失い、封じた文がモデルに漏れる。
        var fences = CensoredFence.FenceSpans(text);
        var result = new System.Text.StringBuilder();
        var pos = 0;
        var fenceIdx = 0;
        (string Name, int Depth)? carry = null;
        while (pos < text.Length)
        {
            if (fenceIdx < fences.Count && fences[fenceIdx].Start <= pos)
            {
                result.Append(text, pos, fences[fenceIdx].End - pos);
                pos = fences[fenceIdx].End;
                fenceIdx++;
                continue;
            }
            var segEnd = fenceIdx < fences.Count ? fences[fenceIdx].Start : text.Length;
            pos = SealSegment(text, pos, segEnd, ref carry, result);
        }
        return result.ToString();
    }

    private static int SealSegment(string text, int start, int end, ref (string Name, int Depth)? carry, System.Text.StringBuilder result)
    {
        var pos = start;
        while (pos < end)
        {
            if (carry is { } c)
            {
                var (sealEnd, depth) = FindRunEnd(text, pos, end, c.Name, c.Depth);
                result.Append(CensoredFence.Wrap(text[pos..sealEnd], FenceExec.Skipped));
                carry = depth == 0 ? null : (c.Name, depth);
                pos = sealEnd;
                continue;
            }
            var m = TagToken().Match(text, pos, end - pos);
            if (!m.Success)
            {
                result.Append(text, pos, end - pos);
                break;
            }
            result.Append(text, pos, m.Index - pos);
            if (IsCloseToken(m.Value))
            {
                pos = m.Index + m.Length;
                continue;
            }
            var openName = TagName(m);
            var (spanEnd, remaining) = FindRunEnd(text, m.Index + m.Length, end, openName, 1);
            result.Append(CensoredFence.Wrap(text[m.Index..spanEnd], FenceExec.Skipped));
            carry = remaining == 0 ? null : (openName, remaining);
            pos = spanEnd;
        }
        return end;
    }

    private static (int End, int Depth) FindRunEnd(string text, int from, int end, string name, int depth)
    {
        var scan = from;
        while (scan < end)
        {
            var t = TagToken().Match(text, scan, end - scan);
            if (!t.Success)
                break;
            scan = t.Index + t.Length;
            if (TagName(t) != name)
                continue;
            depth += IsCloseToken(t.Value) ? -1 : 1;
            if (depth == 0)
                return (scan, 0);
        }
        return (end, depth);
    }

    private static bool IsCloseToken(string token) => token.TrimStart('<', ' ', '\t').StartsWith('/');

    private static string TagName(System.Text.RegularExpressions.Match m) =>
        m.Groups[1].Value.ToLowerInvariant().Replace("-", "").Replace("_", "").Replace(" ", "");
}
