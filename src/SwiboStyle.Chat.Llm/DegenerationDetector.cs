using System.Text.RegularExpressions;

namespace SwiboStyle.Chat.Llm;

/// <summary>生成の縮退（テンプレートのトークン片の漏れ、末尾の長い周期の反復）を検出する。パイプの無い正規のタグ（<c>&lt;think&gt;</c> など）には当てない。</summary>
public static partial class DegenerationDetector
{
    [GeneratedRegex(@"<\|[^<>]{1,64}>|<[^<>]{1,64}\|>|<start_of_turn>|<end_of_turn>|<bos>|<eos>")]
    private static partial Regex TemplateTokenFragment();

    /// <summary>周期の反復を調べる末尾の最大の文字数。</summary>
    private const int TailWindow = 2048;

    /// <summary>周期の反復を調べる最小の文字数。</summary>
    private const int MinLengthForPeriodicCheck = 120;

    /// <summary>反復の周期の上限。</summary>
    private const int MaxPeriod = 64;

    /// <summary>テンプレートのトークン片が 3 個以上、または末尾が周期の反復なら true。</summary>
    public static bool IsDegenerate(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        if (TemplateTokenFragment().Matches(text).Count >= 3)
            return true;

        var trimmed = text.TrimEnd();
        if (trimmed.Length < MinLengthForPeriodicCheck)
            return false;

        var tail = trimmed.Length > TailWindow ? trimmed[^TailWindow..] : trimmed;
        return HasPeriodicRepetition(tail);
    }

    private static bool HasPeriodicRepetition(string tail)
    {
        for (var p = 1; p <= MaxPeriod; p++)
        {
            var run = 0;
            for (var i = tail.Length - 1; i - p >= 0; i--)
            {
                if (tail[i] == tail[i - p])
                    run++;
                else
                    break;
            }
            if (run + p >= Math.Max(120, 6 * p))
                return true;
        }
        return false;
    }

    /// <summary>テンプレートのトークン片だけを取り除く。</summary>
    public static string StripTemplateTokens(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        return TemplateTokenFragment().Replace(text, "");
    }
}
