using SwiboStyle.Chat.Participants;

namespace SwiboStyle.Chat.Channels;

/// <summary>
/// 付与をたどって、チャンネルに誰が入れるかを決める、ただ一つの判定。
/// 返事の配達、メンションの届く範囲、道具の提示がすべてこれを通す。規則は docs/design/architecture.md にある。
/// </summary>
public static class ChannelAccess
{
    /// <summary>参加者がチャンネルに持つ強さ。入れなければ <see langword="null"/>。</summary>
    /// <param name="channelId">チャンネル。</param>
    /// <param name="participant">参加者。</param>
    /// <param name="grants">付与。ほかのチャンネルへの付与が混ざっていてもよい。</param>
    /// <param name="memberships">所属。ほかの参加者の所属が混ざっていてもよい。</param>
    public static ChannelAccessLevel? LevelFor(
        Guid channelId,
        Participant participant,
        IEnumerable<ChannelGrant> grants,
        IEnumerable<GroupMembership> memberships)
    {
        ArgumentNullException.ThrowIfNull(participant);
        ArgumentNullException.ThrowIfNull(grants);
        ArgumentNullException.ThrowIfNull(memberships);

        if (participant.IsRetired)
        {
            return null;
        }

        var groups = memberships
            .Where(m => m.ParticipantId == participant.Id)
            .Select(m => m.GroupId)
            .ToHashSet();

        ChannelAccessLevel? level = null;
        foreach (var grant in grants.Where(g => g.ChannelId == channelId && Enum.IsDefined(g.Level)))
        {
            if (Reaches(grant.Target, participant, groups) && (level is null || grant.Level > level))
            {
                level = grant.Level;
            }
        }

        return level;
    }

    /// <summary>
    /// チャンネルに届いているグループで、その役割を持つ参加者。ロール宛てのタグを展開するときに使う。
    /// 全員に付与されたチャンネルには、すべてのグループが届く。
    /// </summary>
    /// <param name="channelId">チャンネル。</param>
    /// <param name="role">役割。</param>
    /// <param name="grants">付与。</param>
    /// <param name="memberships">所属。</param>
    /// <param name="participants">参加者。引退した者、チャンネルに入れない者、他のインスタンスの者は除く。</param>
    public static IReadOnlySet<Guid> RoleHolders(
        Guid channelId,
        string role,
        IEnumerable<ChannelGrant> grants,
        IEnumerable<GroupMembership> memberships,
        IEnumerable<Participant> participants)
    {
        ArgumentNullException.ThrowIfNull(role);
        ArgumentNullException.ThrowIfNull(participants);

        var grantList = grants.Where(g => g.ChannelId == channelId).ToList();
        var membershipList = memberships.ToList();
        var everyone = grantList.Any(g => g.Target is GrantTarget.EveryoneTarget);
        var groups = grantList
            .Select(g => g.Target)
            .OfType<GrantTarget.GroupTarget>()
            .Select(t => t.GroupId)
            .ToHashSet();

        var candidates = membershipList
            .Where(m => m.Role == role && (everyone || groups.Contains(m.GroupId)))
            .Select(m => m.ParticipantId)
            .ToHashSet();

        return participants
            .Where(p => p.IsLocal && candidates.Contains(p.Id) && LevelFor(channelId, p, grantList, membershipList) is not null)
            .Select(p => p.Id)
            .ToHashSet();
    }

    private static bool Reaches(GrantTarget target, Participant participant, HashSet<Guid> groups) => target switch
    {
        GrantTarget.EveryoneTarget => participant.IsLocal,
        GrantTarget.ParticipantTarget p => p.ParticipantId == participant.Id,
        GrantTarget.GroupTarget g => participant.IsLocal && groups.Contains(g.GroupId),
        _ => false,
    };
}
