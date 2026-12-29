namespace SwiboStyle.Chat.Channels;

/// <summary>チャンネルを付与する相手。</summary>
public abstract record GrantTarget
{
    private GrantTarget()
    {
    }

    /// <summary>そのインスタンスの、引退していない参加者すべて。他のインスタンスの参加者は含まない。</summary>
    public static GrantTarget Everyone { get; } = new EveryoneTarget();

    /// <summary>一人の参加者。</summary>
    public static GrantTarget ToParticipant(Guid participantId) => new ParticipantTarget(participantId);

    /// <summary>グループの所属者。</summary>
    public static GrantTarget ToGroup(Guid groupId) => new GroupTarget(groupId);

    /// <summary>全員への付与。</summary>
    public sealed record EveryoneTarget : GrantTarget;

    /// <summary>一人の参加者への付与。</summary>
    public sealed record ParticipantTarget(Guid ParticipantId) : GrantTarget;

    /// <summary>グループへの付与。</summary>
    public sealed record GroupTarget(Guid GroupId) : GrantTarget;
}
