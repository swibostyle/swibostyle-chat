using System.Text.Json;

namespace SwiboStyle.Chat.Agents;

/// <summary>
/// 自由記述の引数（<see cref="ToolCallText.ContentKeys"/>）に、実際の改行が無く文字どおりの <c>\n</c> があるときに、
/// 道具の結果に添える注意書き。二重エスケープかは字面から決めきれないので、直さず拒まず、知らせるだけにする。
/// </summary>
public static class DoubleEscapeNote
{
    /// <summary>注意書きを出す最小の数（パス1つ程度では出さない）。</summary>
    internal const int MinLiteralNewlines = 2;

    /// <summary>疑いがあれば注意書き（先頭に改行）、無ければ空。</summary>
    public static string For(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object)
            return "";
        foreach (var prop in args.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.String
                || !Array.Exists(ToolCallText.ContentKeys, k => string.Equals(k, prop.Name, StringComparison.OrdinalIgnoreCase)))
                continue;
            var text = prop.Value.GetString() ?? "";
            if (text.Contains('\n'))
                continue;
            var literal = Count(text, "\\n");
            if (literal >= MinLiteralNewlines)
                return $"\n注意：{prop.Name} に実際の改行が無く、文字どおりの「\\n」が {literal} 個あります（二重エスケープの疑い）。"
                    + "意図したものでなければ、次からは改行をそのまま書いてください（届いた本文は書き換えていません）。";
        }
        return "";
    }

    /// <summary><paramref name="token"/> の出現数。</summary>
    private static int Count(string text, string token)
    {
        var n = 0;
        for (var i = text.IndexOf(token, StringComparison.Ordinal); i >= 0; i = text.IndexOf(token, i + token.Length, StringComparison.Ordinal))
            n++;
        return n;
    }
}

