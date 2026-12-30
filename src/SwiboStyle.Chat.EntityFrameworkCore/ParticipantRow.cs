using SwiboStyle.Chat.Participants;

namespace SwiboStyle.Chat.EntityFrameworkCore;

/// <summary>
/// 参加者の表の行。アプリは継承・テーブル分割・シャドウプロパティで列を足せる。
/// 判定の型 <see cref="Participant"/> で必須の値は、ここでも <see langword="required"/> にする（既定値のまま保存させない）。
/// </summary>
public class ParticipantRow
{
    /// <summary>インスタンスをまたいで変わらない ID。</summary>
    public required Guid Id { get; set; }

    /// <summary>ハンドル。</summary>
    public required string Handle { get; set; }

    /// <summary>表示名。</summary>
    public required string DisplayName { get; set; }

    /// <summary>素性。</summary>
    public required ParticipantKind Kind { get; set; }

    /// <summary>
    /// 他のインスタンスの参加者なら、そのインスタンス名。このインスタンスの参加者なら <see langword="null"/>。
    /// このインスタンスの参加者でも、明示して書く（書き忘れると、他のインスタンスの参加者が「全員」に入る）。
    /// </summary>
    public required string? Instance { get; set; }

    /// <summary>引退したか。</summary>
    public required bool IsRetired { get; set; }

    /// <summary>判定に渡す形にする。</summary>
    public Participant ToParticipant() => new(Id, Handle, DisplayName, Kind, Instance, IsRetired);
}
