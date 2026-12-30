namespace SwiboStyle.Chat.Agents;

/// <summary>文字列の小道具。</summary>
internal static class TextUtil
{
    /// <summary>max 文字を超えたら切り詰めて「…」を付ける。</summary>
    public static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..FloorToTextElement(s, max)] + "…";

    /// <summary>index 以下で最も近い書記素クラスタの境界。サロゲートや結合文字を分断しない。</summary>
    public static int FloorToTextElement(string s, int index)
    {
        if (index <= 0)
            return 0;
        if (index >= s.Length)
            return s.Length;
        var pos = 0;
        while (pos < index)
        {
            var len = System.Globalization.StringInfo.GetNextTextElementLength(s.AsSpan(pos));
            if (len <= 0)
                return index;
            if (pos + len > index)
                return pos;
            pos += len;
        }
        return pos;
    }
}
