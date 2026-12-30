namespace SwiboStyle.Chat.Agents;

/// <summary>「これからやる」と述べた一手が、このターンで果たされたかを判定する。</summary>
public static class FollowThroughGate
{
    /// <summary>
    /// 道具の実行に副作用が残ったと数えるか。数えるのは、書き込みで、成功が明示されたものだけ
    /// （申告の無い実行は、却下されていても見分けられないので数えない）。
    /// </summary>
    public static bool CountsAsEffect(ToolCategory category, ToolStatus? outcome) =>
        category == ToolCategory.Write && outcome is ToolStatus.Ok or ToolStatus.Warning;
}
