namespace SwiboStyle.Chat.Participants;

/// <summary>チャンネルに参加しうる者。</summary>
/// <param name="Id">インスタンスをまたいで変わらない ID。使われなくなっても別の参加者に振り直さない。</param>
/// <param name="Handle">同じインスタンスの中で名指しに使うハンドル。</param>
/// <param name="DisplayName">表示名。</param>
/// <param name="Kind">素性。</param>
/// <param name="Instance">
/// 他のインスタンスの参加者なら、そのインスタンス名。このインスタンスの参加者なら <see langword="null"/>。
/// 既定値を置かない（渡し忘れると、他のインスタンスの参加者が「全員」に入る）。
/// </param>
/// <param name="IsRetired">引退したか。引退した参加者は、どのチャンネルにも入れない。</param>
public sealed record Participant(
    Guid Id,
    string Handle,
    string DisplayName,
    ParticipantKind Kind,
    string? Instance,
    bool IsRetired)
{
    /// <summary>このインスタンスの参加者か。</summary>
    public bool IsLocal => Instance is null;
}
