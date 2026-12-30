namespace SwiboStyle.Chat.Agents;

/// <summary>
/// 道具の結果の末尾に、このターンで何回目の実行かと時刻を添える。済んだことを結果そのものが名乗り、同じ呼び出しの繰り返しを抑える。
/// <see cref="ConversationTrim"/> がこの形を読む。
/// </summary>
public static class ToolResultStamp
{
    /// <summary>結果に一行を添える。nthInTurn は 1 始まり。outcome が null なら、区分は書かない。</summary>
    public static string Append(string output, string toolName, int nthInTurn, DateTimeOffset now, ToolStatus? outcome = null)
    {
        var label = outcome is ToolStatus s ? ToolStatusText.Label(s) + "・" : "";
        return $"{output}\n（{label}このターンで {nthInTurn} 回目の {toolName}・{now:HH:mm:ss}）";
    }
}
