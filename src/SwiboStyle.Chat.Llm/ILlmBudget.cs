namespace SwiboStyle.Chat.Llm;

/// <summary>予算の判定の結果。ReservedDay は予約を計上した日（<see cref="DateOnly.DayNumber"/>）で、解放のときに同じ値を渡す（日を跨いでも同じ日に戻すため）。</summary>
public readonly record struct LlmBudgetDecision(bool Allowed, string? Reason, int? ReservedDay = null)
{
    /// <summary>許可。</summary>
    public static readonly LlmBudgetDecision Ok = new(true, null);
    /// <summary>拒否と、その理由。</summary>
    public static LlmBudgetDecision Deny(string reason) => new(false, reason);
}

/// <summary>
/// プロバイダごとの呼び出し回数の上限。ルータは呼ぶ前に <see cref="TryReserveAsync"/> で枠を予約し、失敗したら <see cref="ReleaseAsync"/> で戻す。
/// 解放は、取り消されていないトークンで行う。
/// </summary>
public interface ILlmBudget
{
    /// <summary>1 回分の枠を原子的に予約する。</summary>
    Task<LlmBudgetDecision> TryReserveAsync(int providerId, CancellationToken ct = default);

    /// <summary>予約した枠を戻す。</summary>
    Task ReleaseAsync(int providerId, int? reservedDay, CancellationToken ct = default);
}

/// <summary>上限の無い実装。</summary>
public sealed class NullLlmBudget : ILlmBudget
{
    /// <summary>共有のインスタンス。</summary>
    public static readonly NullLlmBudget Instance = new();
    /// <inheritdoc />
    public Task<LlmBudgetDecision> TryReserveAsync(int providerId, CancellationToken ct = default) => Task.FromResult(LlmBudgetDecision.Ok);
    /// <inheritdoc />
    public Task ReleaseAsync(int providerId, int? reservedDay, CancellationToken ct = default) => Task.CompletedTask;
}
