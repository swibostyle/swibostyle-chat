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
        var s = MarkerPattern().Replace(text, "");
        s = DegenerationDetector.StripTemplateTokens(s);
        if (stripRuntimeTags)
            s = RuntimeTags.Strip(s);
        s = ExtraSpaces().Replace(s, " ");
        return s.Trim();
    }

    /// <summary>モデルに見せる本文にする（検閲フェンスを中身ごと除いてから剥がす）。</summary>
    public static string SanitizeForModel(string? text) =>
        string.IsNullOrEmpty(text) ? "" : Strip(CensoredFence.RemoveForModel(text));

    /// <summary>標識を付ける。</summary>
    public static string Prefix(string text) => $"{Marker} {text}";
}
