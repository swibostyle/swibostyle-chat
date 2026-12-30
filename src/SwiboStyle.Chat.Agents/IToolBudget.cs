namespace SwiboStyle.Chat.Agents;

/// <summary>上限つきで呼んだ結果（許されたか、戻り値、使った数、上限）。</summary>
public readonly record struct ToolBudgetResult<T>(bool Allowed, T? Value, int Used, int Limit)
{
    /// <summary>残りの回数（0 未満にしない）。</summary>
    public int Remaining => Math.Max(0, Limit - Used);
}

/// <summary>道具ごとの日次の呼び出し上限。</summary>
public interface IToolBudget
{
    /// <summary>上限の判定、実行、記録を直列化して行う。上限に達していたら実行しない。実行が失敗したら数えない。</summary>
    Task<ToolBudgetResult<T>> RunGatedAsync<T>(
        string toolName, int dailyLimit, Func<CancellationToken, Task<T>> action, CancellationToken ct = default);
}

/// <summary>上限を設けない実装。</summary>
public sealed class NullToolBudget : IToolBudget
{
    /// <summary>共有の実体。</summary>
    public static readonly NullToolBudget Instance = new();

    /// <inheritdoc/>
    public async Task<ToolBudgetResult<T>> RunGatedAsync<T>(
        string toolName, int dailyLimit, Func<CancellationToken, Task<T>> action, CancellationToken ct = default)
    {
        var value = await action(ct);
        return new ToolBudgetResult<T>(true, value, 0, dailyLimit);
    }
}
