using System.Text;
using System.Text.RegularExpressions;

namespace SwiboStyle.Chat.Llm;

/// <summary>出力に混ざる思考タグ（<c>think</c>／<c>thinking</c>）を扱う。大文字小文字と属性を許し、閉じタグが無ければ末尾までを思考とする。</summary>
public static partial class ThinkTags
{
    [GeneratedRegex(@"<(?:think|thinking)\b[^>]*>(.*?)</(?:think|thinking)>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ClosedBlock();

    [GeneratedRegex(@"<(?:think|thinking)\b[^>]*>(.*)\z", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex OpenBlock();

    /// <summary>思考タグを取り除いた本文だけを返す。</summary>
    public static string Strip(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return "";
        var s = ClosedBlock().Replace(raw, "");
        s = OpenBlock().Replace(s, "");
        return s.Trim();
    }

    /// <summary>思考（タグの中身の連結）と本文に分ける。</summary>
    public static (string Reasoning, string Answer) Split(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return ("", "");

        var sb = new StringBuilder();
        foreach (Match m in ClosedBlock().Matches(raw))
            AppendBlock(sb, m.Groups[1].Value);

        var remainder = ClosedBlock().Replace(raw, "");
        var open = OpenBlock().Match(remainder);
        if (open.Success)
            AppendBlock(sb, open.Groups[1].Value);

        return (sb.ToString().Trim(), Strip(raw));
    }

    private static void AppendBlock(StringBuilder sb, string block)
    {
        var t = block.Trim();
        if (t.Length > 0)
            sb.AppendLine(t);
    }
}
