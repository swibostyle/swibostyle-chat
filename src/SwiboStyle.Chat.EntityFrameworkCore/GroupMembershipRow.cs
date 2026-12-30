using SwiboStyle.Chat.Channels;

namespace SwiboStyle.Chat.EntityFrameworkCore;

/// <summary>
/// グループへの所属の表の行。一人の参加者は、一つのグループに一度だけ所属する。
/// どの値も <see langword="required"/> にする（ID の書き忘れは空の ID どうしで結びつき、役割の書き忘れはロール宛ての配達から黙って外れる）。
/// </summary>
public class GroupMembershipRow
{
    /// <summary>グループ。</summary>
    public required Guid GroupId { get; set; }

    /// <summary>参加者。</summary>
    public required Guid ParticipantId { get; set; }

    /// <summary>役割。役割を持たない所属は <see langword="null"/>。</summary>
    public required string? Role { get; set; }

    /// <summary>判定に渡す形にする。</summary>
    public GroupMembership ToMembership() => new(GroupId, ParticipantId, Role);
}
