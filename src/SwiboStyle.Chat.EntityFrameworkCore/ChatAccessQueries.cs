using Microsoft.EntityFrameworkCore;
using SwiboStyle.Chat.Channels;

namespace SwiboStyle.Chat.EntityFrameworkCore;

/// <summary>
/// 表から付与と所属を読み、<see cref="ChannelAccess"/> の判定に渡す。判定を SQL で書き直さず、同じ関数を通す。
/// </summary>
public static class ChatAccessQueries
{
    /// <summary>参加者がチャンネルに持つ強さ。参加者がいないか、入れなければ <see langword="null"/>。</summary>
    public static async Task<ChannelAccessLevel?> LevelForAsync(
        this DbContext db, Guid channelId, Guid participantId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        var participant = await db.Set<ParticipantRow>().AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == participantId, cancellationToken);
        if (participant is null)
        {
            return null;
        }

        var grants = await GrantsOfAsync(db, channelId, cancellationToken);
        var memberships = await db.Set<GroupMembershipRow>().AsNoTracking()
            .Where(m => m.ParticipantId == participantId)
            .ToListAsync(cancellationToken);

        return ChannelAccess.LevelFor(
            channelId, participant.ToParticipant(), grants, memberships.Select(m => m.ToMembership()));
    }

    /// <summary>チャンネルに届いているグループで、その役割を持つ参加者。</summary>
    public static async Task<IReadOnlySet<Guid>> RoleHoldersAsync(
        this DbContext db, Guid channelId, string role, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(role);

        var grants = await GrantsOfAsync(db, channelId, cancellationToken);
        var holders = await db.Set<GroupMembershipRow>().AsNoTracking()
            .Where(m => m.Role == role)
            .ToListAsync(cancellationToken);
        var holderIds = holders.Select(m => m.ParticipantId).Distinct().ToList();

        // 役割を持つ人の、ほかのグループへの所属も読む（ほかのグループ経由でチャンネルに入れることがある）。
        var memberships = await db.Set<GroupMembershipRow>().AsNoTracking()
            .Where(m => holderIds.Contains(m.ParticipantId))
            .ToListAsync(cancellationToken);
        var participants = await db.Set<ParticipantRow>().AsNoTracking()
            .Where(p => holderIds.Contains(p.Id))
            .ToListAsync(cancellationToken);

        return ChannelAccess.RoleHolders(
            channelId,
            role,
            grants,
            memberships.Select(m => m.ToMembership()),
            participants.Select(p => p.ToParticipant()));
    }

    private static async Task<List<ChannelGrant>> GrantsOfAsync(
        DbContext db, Guid channelId, CancellationToken cancellationToken)
    {
        var rows = await db.Set<ChannelGrantRow>().AsNoTracking()
            .Where(g => g.ChannelId == channelId)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(g => g.ToGrant())];
    }
}
