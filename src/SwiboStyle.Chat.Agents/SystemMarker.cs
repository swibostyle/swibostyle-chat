using System.Text.RegularExpressions;
using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Agents;

/// <summary>
/// 実行系がモデル向けに差し込む行の標識。標識は描画のときに付け、保存しない。
/// 他から来た本文に混じった標識は剥がす。
/// </summary>
public static partial class SystemMarker
{
    /// <summary>標識の文字列。</summary>
    public const string Marker = "[SYSTEM REMINDER]";

    [GeneratedRegex(@"\[\s*SYSTEM[\s_-]*REMINDER\s*\]", RegexOptions.IgnoreCase)]
    private static partial Regex MarkerPattern();

    [GeneratedRegex("[ \t]{2,}")]
    private static partial Regex ExtraSpaces();

    /// <summary>標識、チャットテンプレートの特殊トークン、実行系のタグを剥がす。stripRuntimeTags が false ならタグを残す。</summary>
    public static string Strip(string text, bool stripRuntimeTags = true)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        // ある処理の跡に、別の種類の字句ができることがある（標識の中にタグを挟んだ入力や、
        // 空白をまとめた跡にできるタグなど）。空白の正規化まで含めた全体を、変わらなくなるまで繰り返す。
        // どの処理も文字を増やさないので、必ず止まる。
        var s = text;
        while (true)
        {
            var before = s;
            s = MarkerPattern().Replace(s, "");
            s = DegenerationDetector.StripTemplateTokens(s);
            if (stripRuntimeTags)
                s = RuntimeTags.Strip(s);
            s = ExtraSpaces().Replace(s, " ").Trim();
            if (s.Length == before.Length)
                return s;
        }
    }

    /// <summary>
    /// モデルに見せる本文にする（検閲フェンスを中身ごと除いてから剥がす）。
    /// フェンスの除去と剥がしの全体を、変わらなくなるまで繰り返す。出てきた本文には、どの字句も残らない。
    /// </summary>
    public static string SanitizeForModel(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        var s = text;
        while (true)
        {
            var before = s;
            s = Strip(CensoredFence.RemoveForModel(s));
            if (s.Length == before.Length)
                return s;
        }
    }

    /// <summary>標識を付ける。</summary>
    public static string Prefix(string text) => $"{Marker} {text}";
}
