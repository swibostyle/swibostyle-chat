using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace SwiboStyle.Chat.Llm;

/// <summary>
/// プロバイダごとの同時実行数を管理する。優先度・候補・ActorKey の排他をここに集め、付与の判定は <see cref="LeaseGranting.Plan"/> に任せる。
/// どの候補にも恒久的に付与できない待機者は、待たせずに <see cref="InvalidOperationException"/> にする。
/// </summary>
public sealed class ProviderLeasePool(ILogger<ProviderLeasePool>? logger = null)
{
    private sealed class Entry
    {
        public required LeaseWaiter Waiter;
        public required TaskCompletionSource<string> Tcs;
    }

    private readonly object _gate = new();
    private IReadOnlyDictionary<string, ProviderSlotConfig> _configs = new Dictionary<string, ProviderSlotConfig>();
    private readonly Dictionary<string, int> _usedSlots = new();
    private readonly HashSet<int> _busyActors = new();
    private readonly List<Entry> _pending = new();
    private readonly Dictionary<string, List<ActiveLease>> _active = new();
    private long _nextSeq;

    /// <summary>プロバイダのスロット構成を差し替える。空きが増えれば再び付与し、恒久的に付与できなくなった待機者は失敗させる。</summary>
    public void UpdateProviders(IReadOnlyDictionary<string, ProviderSlotConfig> configs)
    {
        lock (_gate)
        {
            _configs = configs;
            foreach (var entry in _pending.Where(e => !CanEverGrant(e.Waiter, configs)).ToList())
            {
                _pending.Remove(entry);
                entry.Tcs.TrySetException(NeverGrantable(entry.Waiter));
            }
            Grant();
        }
    }

    /// <summary>
    /// 候補の空きを待ってリースを取る。actorKey が非 null なら、同じ値のリースが解放されるまで付与しない。
    /// 恒久的に付与できないときは待たずに <see cref="InvalidOperationException"/>。付与と取り消しが競合すると付与が勝つことがあるので、呼び出し側は取得後に ct を確かめる。
    /// displayActorKey は表示専用。
    /// </summary>
    public Task<ProviderLease> AcquireAsync(WorkTier tier, IReadOnlyList<string> orderedCandidates, int? actorKey, CancellationToken ct, int? displayActorKey = null)
    {
        if (orderedCandidates.Count == 0)
            throw new ArgumentException("候補プロバイダが1つも指定されていません。", nameof(orderedCandidates));
        ct.ThrowIfCancellationRequested();

        Entry entry;
        lock (_gate)
        {
            var waiter = new LeaseWaiter(tier, _nextSeq++, orderedCandidates, actorKey, displayActorKey);
            if (!CanEverGrant(waiter, _configs))
                throw NeverGrantable(waiter);
            entry = new Entry
            {
                Waiter = waiter,
                Tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously),
            };
            _pending.Add(entry);
            Grant();
        }

        return AwaitLeaseAsync(entry, ct);
    }

    /// <summary>
    /// 待たずにこの 1 回の呼び出しを使用中として数える。満杯でも進む。
    /// 空きを待つと、リースを持ったまま互いの空きを待つ循環ができるため。displayActorKey は表示専用で、排他には加えない。
    /// </summary>
    public ProviderLease BeginCall(string provider, int? displayActorKey = null)
    {
        lock (_gate)
        {
            _usedSlots[provider] = _usedSlots.GetValueOrDefault(provider) + 1;
            AddActive(provider, new ActiveLease(displayActorKey, Tier: null, Fallback: true));
        }
        return new ProviderLease(this, provider, actorKey: displayActorKey, releasesBusyActor: false);
    }

    /// <summary>使用状況・付与中のリース・待機者の写しを返す。</summary>
    public PoolSnapshot Snapshot()
    {
        lock (_gate)
        {
            var providers = new Dictionary<string, ProviderSlotStatus>();
            foreach (var (name, cfg) in _configs)
            {
                var active = _active.TryGetValue(name, out var list) ? (IReadOnlyList<ActiveLease>)list.ToList() : [];
                providers[name] = new ProviderSlotStatus(_usedSlots.GetValueOrDefault(name), cfg.MaxConcurrent, active);
            }
            foreach (var (name, used) in _usedSlots)
            {
                if (used <= 0 || providers.ContainsKey(name))
                    continue;
                var active = _active.TryGetValue(name, out var list) ? (IReadOnlyList<ActiveLease>)list.ToList() : [];
                providers[name] = new ProviderSlotStatus(used, Max: 0, active);
            }

            var pending = _pending
                .Select(e => new PendingStatus(e.Waiter.Tier, e.Waiter.ActorKey, e.Waiter.Candidates.ToList()))
                .ToList();

            return new PoolSnapshot(providers, pending);
        }
    }

    private void AddActive(string provider, ActiveLease lease)
    {
        if (!_active.TryGetValue(provider, out var list))
            _active[provider] = list = new List<ActiveLease>();
        list.Add(lease);
    }

    // actorKey が一致する 1 件を除く。表示専用の集計なので、同じ鍵の行は区別しない。
    private void RemoveActive(string provider, int? actorKey)
    {
        if (!_active.TryGetValue(provider, out var list))
            return;
        var idx = list.FindIndex(a => a.ActorKey == actorKey);
        if (idx < 0)
            return;
        list.RemoveAt(idx);
        if (list.Count == 0)
            _active.Remove(provider);
    }

    /// <summary>未知のプロバイダは無制限に付与するので、常に可。</summary>
    private static bool CanEverGrant(LeaseWaiter waiter, IReadOnlyDictionary<string, ProviderSlotConfig> configs)
        => waiter.Candidates.Any(c => !configs.TryGetValue(c, out var config)
            || (config.MaxConcurrent > 0 && (waiter.Tier != WorkTier.Low || config.AcceptsBackgroundTasks)));

    private static InvalidOperationException NeverGrantable(LeaseWaiter waiter)
        => new($"どの候補プロバイダにも付与できません（tier={waiter.Tier}・候補=[{string.Join(", ", waiter.Candidates)}]）。"
            + (waiter.Tier == WorkTier.Low ? "背景タスク（Low）を受けるプロバイダが候補にありません。" : ""));

    private async Task<ProviderLease> AwaitLeaseAsync(Entry entry, CancellationToken ct)
    {
        using var registration = ct.Register(() =>
        {
            lock (_gate)
            {
                if (_pending.Remove(entry))
                    entry.Tcs.TrySetCanceled(ct);
            }
        });

        if (logger is not null)
        {
            var elapsed = Stopwatch.StartNew();
            var warned = false;
            while (!entry.Tcs.Task.IsCompleted)
            {
                var completed = await Task.WhenAny(entry.Tcs.Task, Task.Delay(TimeSpan.FromSeconds(30), ct)).ConfigureAwait(false);
                if (completed == entry.Tcs.Task || ct.IsCancellationRequested)
                    break;
                if (!warned)
                {
                    warned = true;
                    logger.LogInformation(
                        "プロバイダ枠の空き待ちが {Seconds} 秒を超えています（tier={Tier}・候補={Candidates}）",
                        (long)elapsed.Elapsed.TotalSeconds, entry.Waiter.Tier, string.Join(", ", entry.Waiter.Candidates));
                }
            }
        }

        var provider = await entry.Tcs.Task.ConfigureAwait(false);
        // 表示の行と同じ鍵で返す。排他の解放は、排他の鍵で付与した場合だけ。
        return new ProviderLease(this, provider, entry.Waiter.ActorKey ?? entry.Waiter.DisplayActorKey,
            releasesBusyActor: entry.Waiter.ActorKey is not null);
    }

    /// <summary>リースの返却。releasesBusyActor が false のリースは、排他の状態に触れない。</summary>
    internal void Release(string provider, int? actorKey, bool releasesBusyActor)
    {
        lock (_gate)
        {
            if (_usedSlots.TryGetValue(provider, out var used) && used > 1)
                _usedSlots[provider] = used - 1;
            else
                _usedSlots.Remove(provider);

            RemoveActive(provider, actorKey);

            if (releasesBusyActor && actorKey is int key)
                _busyActors.Remove(key);

            Grant();
        }
    }

    private void Grant()
    {
        if (_pending.Count == 0)
            return;

        var waiters = new List<LeaseWaiter>(_pending.Count);
        var byWaiter = new Dictionary<LeaseWaiter, Entry>(ReferenceEqualityComparer.Instance);
        foreach (var entry in _pending)
        {
            waiters.Add(entry.Waiter);
            byWaiter[entry.Waiter] = entry;
        }

        var plan = LeaseGranting.Plan(waiters, _usedSlots, _configs, _busyActors);
        foreach (var (waiter, provider) in plan)
        {
            if (!byWaiter.TryGetValue(waiter, out var entry))
                continue;

            _pending.Remove(entry);
            _usedSlots[provider] = _usedSlots.GetValueOrDefault(provider) + 1;
            AddActive(provider, new ActiveLease(waiter.ActorKey ?? waiter.DisplayActorKey, waiter.Tier,
                Fallback: waiter.ActorKey is null && waiter.DisplayActorKey is not null));
            if (waiter.ActorKey is int key)
                _busyActors.Add(key);
            entry.Tcs.TrySetResult(provider);
        }
    }
}

/// <summary>取得済みのリース。破棄でスロットと排他を返す。二重の破棄は何もしない。</summary>
public sealed class ProviderLease : IAsyncDisposable
{
    private readonly ProviderLeasePool _pool;
    private readonly int? _actorKey;
    private readonly bool _releasesBusyActor;
    private int _disposed;

    /// <summary>付与されたプロバイダ名。</summary>
    public string ProviderName { get; }

    internal ProviderLease(ProviderLeasePool pool, string providerName, int? actorKey, bool releasesBusyActor = true)
    {
        _pool = pool;
        ProviderName = providerName;
        _actorKey = actorKey;
        _releasesBusyActor = releasesBusyActor;
    }

    /// <summary>リースを返す。</summary>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _pool.Release(ProviderName, _actorKey, _releasesBusyActor);
        return ValueTask.CompletedTask;
    }
}

/// <summary>付与中のリース 1 件。Tier が null はコールリース。ActorKey は表示用も含む。Fallback はリース先とは別のプロバイダで実行中のもの。</summary>
public readonly record struct ActiveLease(int? ActorKey, WorkTier? Tier, bool Fallback = false);

/// <summary>1 プロバイダの使用状況。Max は設定上の同時実行数（設定に無いプロバイダは 0）。</summary>
public sealed record ProviderSlotStatus(int Used, int Max, IReadOnlyList<ActiveLease> Active);

/// <summary>待機中の 1 件。</summary>
public sealed record PendingStatus(WorkTier Tier, int? ActorKey, IReadOnlyList<string> Candidates);

/// <summary><see cref="ProviderLeasePool.Snapshot"/> の結果。呼び出し時点の写し。</summary>
public sealed record PoolSnapshot(IReadOnlyDictionary<string, ProviderSlotStatus> Providers, IReadOnlyList<PendingStatus> Pending);
