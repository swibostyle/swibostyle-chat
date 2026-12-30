namespace SwiboStyle.Chat.EntityFrameworkCore;

/// <summary>付与先の種類。表では文字列で持つ。</summary>
public enum GrantTargetKind
{
    /// <summary>全員。</summary>
    Everyone,

    /// <summary>一人の参加者。</summary>
    Participant,

    /// <summary>グループ。</summary>
    Group,
}
