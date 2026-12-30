using System.Text.RegularExpressions;

namespace SwiboStyle.Chat.Agents;

/// <summary>検閲フェンスに添える、実行の扱い。</summary>
public enum FenceExec
{
    /// <summary>指定なし。</summary>
    None,

    /// <summary>実行した。</summary>
    Ok,

    /// <summary>実行していない。</summary>
    Skipped,

    /// <summary>失敗した。</summary>
    Error,

    /// <summary>推論の漏れ。</summary>
    Leak,

    /// <summary>封じた。</summary>
    Sealed,
}

/// <summary>モデルに見せない区間を包むフェンス。壊れたフェンスは、隠しすぎる側に倒す。</summary>
public static partial class CensoredFence
{
    /// <summary>閉じの字句。</summary>
    public const string Close = "</censored>";

    [GeneratedRegex(@"<\s*censored(\s[^>]*)?>", RegexOptions.IgnoreCase)]
    private static partial Regex OpenToken();

    [GeneratedRegex(@"<\s*/\s*censored\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex CloseToken();

    [GeneratedRegex(@"<\s*/?\s*censored\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex AnyToken();

    [GeneratedRegex(@"exec\s*=\s*""(ok|skipped|error|leak|sealed)""", RegexOptions.IgnoreCase)]
    private static partial Regex ExecAttr();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ExtraNewlines();

    /// <summary>開きの字句。</summary>
    public static string Open(FenceExec exec) => exec switch
    {
        FenceExec.Ok => "<censored exec=\"ok\">",
        FenceExec.Skipped => "<censored exec=\"skipped\">",
        FenceExec.Error => "<censored exec=\"error\">",
        FenceExec.Leak => "<censored exec=\"leak\">",
        FenceExec.Sealed => "<censored exec=\"sealed\">",
        _ => "<censored>",
    };

    /// <summary>
    /// フェンスの字句だけを剥がし、中身は残す。
    /// 剥がした跡に新しい字句ができることがあるので（字句の中に字句を挟んだ入力）、無くなるまで繰り返す。
    /// </summary>
    public static string StripTokens(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        while (AnyToken().IsMatch(text))
            text = AnyToken().Replace(text, "");
        return text;
    }

    /// <summary>断片をフェンスで包む。中身の字句は剥がすので、中から閉じることはできない。</summary>
    public static string Wrap(string fragment, FenceExec exec) =>
        $"{Open(exec)}\n{StripTokens(fragment).Trim('\n')}\n{Close}";

    /// <summary>本文中のフェンスの範囲。</summary>
    public static List<(int Start, int End)> FenceSpans(string text)
    {
        var spans = new List<(int Start, int End)>();
        if (string.IsNullOrEmpty(text))
            return spans;
        var pos = 0;
        while (pos < text.Length)
        {
            var open = OpenToken().Match(text, pos);
            if (!open.Success)
                break;
            var close = CloseToken().Match(text, open.Index + open.Length);
            var end = close.Success ? close.Index + close.Length : text.Length;
            spans.Add((open.Index, end));
            pos = end;
        }
        return spans;
    }

    /// <summary>フェンスを中身ごと除く。閉じの無い開きは末尾まで除き、孤立した字句も除く。</summary>
    public static string RemoveForModel(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        var sb = new System.Text.StringBuilder();
        var pos = 0;
        while (pos < text.Length)
        {
            var open = OpenToken().Match(text, pos);
            if (!open.Success)
                break;
            sb.Append(text, pos, open.Index - pos);
            var close = CloseToken().Match(text, open.Index + open.Length);
            if (!close.Success)
            {
                pos = text.Length;
                break;
            }
            pos = close.Index + close.Length;
        }
        sb.Append(text, pos, text.Length - pos);
        var cleaned = AnyToken().Replace(sb.ToString(), "");
        return ExtraNewlines().Replace(cleaned, "\n\n").Trim();
    }

    /// <summary>本文を、平文とフェンスに分けた一区間。</summary>
    public sealed record Segment(bool Fenced, string Text, FenceExec Exec = FenceExec.None);

    /// <summary>本文を区間に分ける。</summary>
    public static IReadOnlyList<Segment> Segments(string text)
    {
        var result = new List<Segment>();
        if (string.IsNullOrEmpty(text))
            return result;
        var pos = 0;
        while (pos < text.Length)
        {
            var open = OpenToken().Match(text, pos);
            if (!open.Success)
                break;
            if (open.Index > pos)
                result.Add(new Segment(false, text[pos..open.Index]));
            var exec = ExecAttr().Match(open.Value) is { Success: true } m
                ? m.Groups[1].Value.ToLowerInvariant() switch
                {
                    "ok" => FenceExec.Ok,
                    "skipped" => FenceExec.Skipped,
                    "error" => FenceExec.Error,
                    "leak" => FenceExec.Leak,
                    "sealed" => FenceExec.Sealed,
                    _ => FenceExec.None,
                }
                : FenceExec.None;
            var close = CloseToken().Match(text, open.Index + open.Length);
            if (!close.Success)
            {
                result.Add(new Segment(true, text[(open.Index + open.Length)..].Trim('\n'), exec));
                return result;
            }
            result.Add(new Segment(true, text[(open.Index + open.Length)..close.Index].Trim('\n'), exec));
            pos = close.Index + close.Length;
        }
        if (pos < text.Length)
            result.Add(new Segment(false, text[pos..]));
        return result;
    }

    /// <summary>指定した扱いのフェンスだけを外し、中身を平文に戻す。外した数も返す。</summary>
    public static (string Text, int Unwrapped) UnwrapExec(string text, FenceExec exec)
    {
        if (string.IsNullOrEmpty(text) || !Contains(text))
            return (text, 0);
        var sb = new System.Text.StringBuilder();
        var pos = 0;
        var count = 0;
        while (pos < text.Length)
        {
            var open = OpenToken().Match(text, pos);
            if (!open.Success)
                break;
            var close = CloseToken().Match(text, open.Index + open.Length);
            var end = close.Success ? close.Index + close.Length : text.Length;
            var thisExec = ExecAttr().Match(open.Value) is { Success: true } m
                && m.Groups[1].Value.Equals(ExecName(exec), StringComparison.OrdinalIgnoreCase);
            sb.Append(text, pos, open.Index - pos);
            if (thisExec)
            {
                var innerEnd = close.Success ? close.Index : text.Length;
                sb.Append(text[(open.Index + open.Length)..innerEnd].Trim('\n'));
                count++;
            }
            else
                sb.Append(text, open.Index, end - open.Index);
            pos = end;
        }
        sb.Append(text, pos, text.Length - pos);
        return (sb.ToString(), count);
    }

    private static string ExecName(FenceExec exec) => exec switch
    {
        FenceExec.Ok => "ok",
        FenceExec.Skipped => "skipped",
        FenceExec.Error => "error",
        FenceExec.Leak => "leak",
        FenceExec.Sealed => "sealed",
        _ => "",
    };

    /// <summary>フェンスの字句を含むか。</summary>
    public static bool Contains(string? text) =>
        !string.IsNullOrEmpty(text) && AnyToken().IsMatch(text);
}
