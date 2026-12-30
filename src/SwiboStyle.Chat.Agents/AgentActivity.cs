namespace SwiboStyle.Chat.Agents;

/// <summary>処理中の台帳に載っている参加者の位相。二重導出の防止は、台帳に載っているかどうかだけを見る。</summary>
public enum AgentActivityPhase
{
    /// <summary>登録済みで、開始を待っている。</summary>
    Waiting,

    /// <summary>ターンを実行している。</summary>
    Running,

    /// <summary>ターンが終わり、回収を待っている。</summary>
    Completed,
}

/// <summary>プロセス内の、処理中の参加者の台帳。位相の書き手はディスパッチャと実行中のタスクで、画面などは読むだけ。</summary>
public sealed class AgentActivity
{
    private readonly object _gate = new();
    private readonly Dictionary<int, AgentActivityPhase> _phases = new();
    private readonly Dictionary<int, long> _deferred = new();

    /// <summary>表示に影響する変化があったときに発火する。</summary>
    public event Action? Changed;

    /// <summary>ターンを実行中か。</summary>
    public bool IsActive(int actorId)
    {
        lock (_gate)
            return _phases.TryGetValue(actorId, out var phase) && phase == AgentActivityPhase.Running;
    }

    /// <summary>台帳に載っているか（位相は問わない）。二重導出の防止に使う。</summary>
    public bool InFlight(int actorId)
    {
        lock (_gate)
            return _phases.ContainsKey(actorId);
    }

    /// <summary>台帳に載っている数。</summary>
    public int InFlightCount
    {
        get
        {
            lock (_gate)
                return _phases.Count;
        }
    }

    /// <summary>台帳に登録する（待ち）。表示に影響しないので <see cref="Changed"/> は発火しない。</summary>
    public void Enter(int actorId)
    {
        lock (_gate)
            _phases[actorId] = AgentActivityPhase.Waiting;
    }

    /// <summary>登録済みの参加者を実行中にする。</summary>
    public void MarkRunning(int actorId)
    {
        lock (_gate)
        {
            if (!_phases.ContainsKey(actorId))
                return;
            _phases[actorId] = AgentActivityPhase.Running;
        }
        Raise();
    }

    /// <summary>登録済みの参加者を完了にする。</summary>
    public void MarkCompleted(int actorId)
    {
        lock (_gate)
        {
            if (!_phases.ContainsKey(actorId))
                return;
            _phases[actorId] = AgentActivityPhase.Completed;
        }
        Raise();
    }

    /// <summary>台帳から回収する。</summary>
    public void Remove(int actorId)
    {
        lock (_gate)
            _phases.Remove(actorId);
    }

    /// <summary>
    /// 開始を見送っている（入場待ち）ことを記録する。複数回呼ばれたら、最も早い強行予定を保つ。
    /// 戻り値は、新たに入場待ちになったか。
    /// </summary>
    public bool MarkDeferred(int actorId, long forceAtUnix)
    {
        bool added, changed;
        lock (_gate)
        {
            added = !_deferred.TryGetValue(actorId, out var existing);
            var next = added ? forceAtUnix : Math.Min(existing, forceAtUnix);
            changed = added || next != existing;
            _deferred[actorId] = next;
        }
        if (changed)
            Raise();
        return added;
    }

    /// <summary>入場待ちを解く。</summary>
    public void ClearDeferred(int actorId)
    {
        bool removed;
        lock (_gate)
            removed = _deferred.Remove(actorId);
        if (removed)
            Raise();
    }

    /// <summary>入場待ちを、いま残っている証拠に合わせる。渡されない参加者の入場待ちは解き、渡された参加者の強行予定は置き換える。</summary>
    public void RetainDeferred(IReadOnlyDictionary<int, long> pendingForceAt)
    {
        var changed = false;
        lock (_gate)
        {
            foreach (var id in _deferred.Keys.Where(k => !pendingForceAt.ContainsKey(k)).ToList())
                changed |= _deferred.Remove(id);
            foreach (var id in _deferred.Keys.ToList())
            {
                var next = pendingForceAt[id];
                if (_deferred[id] != next)
                {
                    _deferred[id] = next;
                    changed = true;
                }
            }
        }
        if (changed)
            Raise();
    }

    /// <summary>入場待ちなら、強行予定の時刻（Unix 秒）。そうでなければ null。</summary>
    public long? DeferredForceAt(int actorId)
    {
        lock (_gate)
            return _deferred.TryGetValue(actorId, out var at) ? at : null;
    }

    private void Raise() => Changed?.Invoke();
}
