namespace SwiboStyle.Chat.Channels;

/// <summary>参加者のグループへの所属。</summary>
/// <param name="GroupId">グループ。</param>
/// <param name="ParticipantId">所属する参加者。</param>
/// <param name="Role">グループの中での役割。役割の種類はアプリが決める。役割を持たない所属は <see langword="null"/>。</param>
public sealed record GroupMembership(Guid GroupId, Guid ParticipantId, string? Role);
