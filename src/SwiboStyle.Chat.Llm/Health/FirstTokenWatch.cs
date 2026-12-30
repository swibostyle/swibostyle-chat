namespace SwiboStyle.Chat.Llm.Health;

/// <summary>最初のトークンを待つあいだの判定。</summary>
public enum FirstTokenVerdict
{
    /// <summary>待ち続ける。</summary>
    KeepWaiting,

    /// <summary>サーバが停止している。</summary>
    AbortServerDown,

    /// <summary>サーバは応答するが、要求が処理された形跡が無い。</summary>
    AbortRequestLost,
}

/// <summary>判定に使う連続回数。呼び出し側が持つ。</summary>
public struct FirstTokenWatchState
{
    /// <summary>何もロードされていない観測の連続回数。</summary>
    public int ConsecutiveIdle;

    /// <summary>プローブ失敗の連続回数。</summary>
    public int ConsecutiveOffline;
}

/// <summary>プローブの観測から、待ち続けてよいかを判定する。一時的な失敗があるので、1 回の観測では打ち切らない。</summary>
public static class FirstTokenWatch
{
    /// <summary>打ち切る、アイドル観測の連続回数。</summary>
    public const int IdleObservationsToAbort = 2;

    /// <summary>打ち切る、オフライン観測の連続回数。</summary>
    public const int OfflineObservationsToAbort = 2;

    /// <summary>観測 1 件を判定する。</summary>
    public static FirstTokenVerdict Evaluate(ProbeObservation obs, string targetModel, ref FirstTokenWatchState state)
    {
        if (!obs.Online)
        {
            state.ConsecutiveIdle = 0;
            state.ConsecutiveOffline++;
            return state.ConsecutiveOffline >= OfflineObservationsToAbort
                ? FirstTokenVerdict.AbortServerDown
                : FirstTokenVerdict.KeepWaiting;
        }

        state.ConsecutiveOffline = 0;

        // ps の一覧が取れない接続先では判定しない。空を「アイドル」と読むと、生成中の要求を打ち切ってしまう。
        if (!obs.LoadedModelsKnown)
        {
            state.ConsecutiveIdle = 0;
            return FirstTokenVerdict.KeepWaiting;
        }

        // ps はタグ付きの名前を返すので、前方一致で見る。
        if (obs.LoadedModels.Any(m => m.StartsWith(targetModel, StringComparison.OrdinalIgnoreCase)))
        {
            state.ConsecutiveIdle = 0;
            return FirstTokenVerdict.KeepWaiting;
        }

        if (obs.LoadedModels.Count > 0)
        {
            state.ConsecutiveIdle = 0;
            return FirstTokenVerdict.KeepWaiting;
        }

        state.ConsecutiveIdle++;
        return state.ConsecutiveIdle >= IdleObservationsToAbort
            ? FirstTokenVerdict.AbortRequestLost
            : FirstTokenVerdict.KeepWaiting;
    }
}
