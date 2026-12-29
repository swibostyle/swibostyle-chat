using System.Text.RegularExpressions;

namespace SwiboStyle.Chat.Mentions;

/// <summary>
/// 本文から <c>@handle</c> と <c>@handle@instance</c> を拾う、ただ一つの解析。
/// 規則は docs/design/mentions.md にある。
/// </summary>
public static partial class MentionGrammar
{
    [GeneratedRegex(
        @"(?<![A-Za-z0-9_.+\-])@(?<handle>[A-Za-z0-9_]+)(?:@(?<instance>[A-Za-z0-9](?:[A-Za-z0-9_\-]*[A-Za-z0-9])?))?",
        RegexOptions.CultureInvariant)]
    private static partial Regex Token();

    /// <summary>本文の中のメンションを、現れた順に返す。</summary>
    public static IReadOnlyList<MentionToken> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var tokens = new List<MentionToken>();
        foreach (Match match in Token().Matches(text))
        {
            var end = match.Index + match.Length;
            var instance = match.Groups["instance"];
            if (IsCutShort(text, end, instance.Success))
            {
                continue;
            }

            tokens.Add(new MentionToken(
                match.Index,
                match.Length,
                match.Groups["handle"].Value,
                instance.Success ? instance.Value : null));
        }

        return tokens;
    }

    private static bool IsCutShort(string text, int end, bool qualified)
    {
        if (end >= text.Length)
        {
            return false;
        }

        var next = text[end];
        if (next == '@')
        {
            return true;
        }

        // インスタンス名は英数字で終わるので、続く _ や - は名前の途中で切れたしるし。
        if (qualified && (next is '_' or '-'))
        {
            return true;
        }

        return next == '.' && end + 1 < text.Length && char.IsAsciiLetterOrDigit(text[end + 1]);
    }
}
