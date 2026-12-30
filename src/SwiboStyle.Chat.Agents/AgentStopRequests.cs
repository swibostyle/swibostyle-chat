namespace SwiboStyle.Chat.Agents;

/// <summary>
/// 人が実行中のターンを止める要求の台帳（プロセス内で、保存しない）。
/// モデルの呼び出しは <see cref="TurnScope.Token"/> で途中でも切り、道具の実行中は切らずに区切りで <see cref="TurnScope.Requested"/> を見る。
/// </summary>
public sealed class AgentStopRequests
{
    private readonly object _gate = new();
    private readonly Dictionary<int, TurnScope> _turns = new();

    /// <summary>ターンの開始と終了、停止の要求で発火する（引数は参加者の Id）。</summary>
    public event Action<int>? Changed;

    /// <summary>実行中のターン一本ぶん。Dispose でターンが終わり、台帳から外れる。</summary>
    public sealed class TurnScope : IDisposable
    {
        private readonly AgentStopRequests _owner;
        private readonly CancellationTokenSource _cts;

        internal TurnScope(AgentStopRequests owner, int actorId, CancellationToken outer)
        {
            _owner = owner;
            ActorId = actorId;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        }

        /// <summary>ターンを実行している参加者の Id。</summary>
        public int ActorId { get; }

        /// <summary>モデルの呼び出し用のトークン。保存には使わない（途中で切ると副作用が半端になる）。</summary>
        public CancellationToken Token => _cts.Token;

        /// <summary>停止が要求されたか。</summary>
        public bool Requested { get; private set; }

        /// <summary>停止を要求した人の Id（分からなければ null）。</summary>
        public int? RequestedBy { get; private set; }

        internal void Stop(int? byActorId)
        {
            if (Requested)
                return;
            Requested = true;
            RequestedBy = byActorId;
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>ターンを終える。</summary>
        public void Dispose()
        {
            _owner.End(this);
            _cts.Dispose();
        }
    }

    /// <summary>ターンの開始を登録する。同じ参加者の前のスコープが残っていれば置き換える。</summary>
    public TurnScope Begin(int actorId, CancellationToken outer)
    {
        var scope = new TurnScope(this, actorId, outer);
        lock (_gate)
            _turns[actorId] = scope;
        Changed?.Invoke(actorId);
        return scope;
    }

    private void End(TurnScope scope)
    {
        lock (_gate)
        {
            if (_turns.TryGetValue(scope.ActorId, out var current) && ReferenceEquals(current, scope))
                _turns.Remove(scope.ActorId);
        }
        Changed?.Invoke(scope.ActorId);
    }

    /// <summary>実行中のターンに停止を要求する。ターンが無ければ false。</summary>
    public bool RequestStop(int actorId, int? byActorId = null)
    {
        TurnScope? scope;
        lock (_gate)
            _turns.TryGetValue(actorId, out scope);
        if (scope is null)
            return false;
        scope.Stop(byActorId);
        Changed?.Invoke(actorId);
        return true;
    }

    /// <summary>この参加者のターンが実行中か。</summary>
    public bool InFlight(int actorId)
    {
        lock (_gate)
            return _turns.ContainsKey(actorId);
    }

    /// <summary>この参加者の実行中のターンに、停止が要求されているか。</summary>
    public bool IsRequested(int actorId)
    {
        lock (_gate)
            return _turns.TryGetValue(actorId, out var scope) && scope.Requested;
    }
}
