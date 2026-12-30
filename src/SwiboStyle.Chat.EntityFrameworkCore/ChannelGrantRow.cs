using SwiboStyle.Chat.Channels;

namespace SwiboStyle.Chat.EntityFrameworkCore;

/// <summary>
/// チャンネルへの付与の表の行。付与先と強さは <see langword="required"/> にする
/// （付与先の種類の既定値は「全員」なので、書き忘れると全員への付与になる）。
/// </summary>
public class ChannelGrantRow
{
    /// <summary>ID。</summary>
    public required Guid Id { get; set; }

    /// <summary>チャンネル。</summary>
    public required Guid ChannelId { get; set; }

    /// <summary>付与先の種類。</summary>
    public required GrantTargetKind TargetKind { get; set; }

    /// <summary>付与先の参加者かグループの ID。全員への付与では <see langword="null"/>。表の制約でも揃えている。</summary>
    public required Guid? TargetId { get; set; }

    /// <summary>強さ。</summary>
    public required ChannelAccessLevel Level { get; set; }

    /// <summary>判定に渡す形と同じ付与から、行を作る。</summary>
    public static ChannelGrantRow From(ChannelGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);

        var (kind, id) = grant.Target switch
        {
            GrantTarget.EveryoneTarget => (GrantTargetKind.Everyone, (Guid?)null),
            GrantTarget.ParticipantTarget p => (GrantTargetKind.Participant, p.ParticipantId),
            GrantTarget.GroupTarget g => (GrantTargetKind.Group, g.GroupId),
            _ => throw new ArgumentException("知らない付与先です。", nameof(grant)),
        };

        return new ChannelGrantRow
        {
            Id = Guid.NewGuid(),
            ChannelId = grant.ChannelId,
            TargetKind = kind,
            TargetId = id,
            Level = grant.Level,
        };
    }

    /// <summary>判定に渡す形にする。</summary>
    public ChannelGrant ToGrant()
    {
        var target = TargetKind switch
        {
            GrantTargetKind.Everyone when TargetId is null => GrantTarget.Everyone,
            GrantTargetKind.Participant when TargetId is Guid id => GrantTarget.ToParticipant(id),
            GrantTargetKind.Group when TargetId is Guid id => GrantTarget.ToGroup(id),
            _ => throw new InvalidOperationException($"付与 {Id} の付与先が壊れています（{TargetKind}・{TargetId}）。"),
        };

        if (!Enum.IsDefined(Level))
        {
            throw new InvalidOperationException($"付与 {Id} の強さが壊れています（{Level}）。");
        }

        return new ChannelGrant(ChannelId, target, Level);
    }
}
