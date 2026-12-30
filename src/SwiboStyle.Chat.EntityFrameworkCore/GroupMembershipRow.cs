using SwiboStyle.Chat.Channels;

namespace SwiboStyle.Chat.EntityFrameworkCore;

/// <summary>グループへの所属の表の行。一人の参加者は、一つのグループに一度だけ所属する。</summary>
public class GroupMembershipRow
{
    /// <summary>グループ。</summary>
    public Guid GroupId { get; set; }

    /// <summary>参加者。</summary>
    public Guid ParticipantId { get; set; }

    /// <summary>役割。役割を持たない所属は <see langword="null"/>。</summary>
    public string? Role { get; set; }

    /// <summary>判定に渡す形にする。</summary>
    public GroupMembership ToMembership() => new(GroupId, ParticipantId, Role);
}
