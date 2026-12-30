using System.Threading.Channels;

namespace SwiboStyle.Chat.Llm.Health;

/// <summary>プロバイダの疎通の状態の写し。Online が null は未確認。LastCallWasError は、最後に完了した呼び出しがエラーだったか。</summary>
public sealed record ProviderHealthSnapshot(bool? Online, long LastCallOkTsUnix, long LastCallErrorTsUnix, string? LastCallError, long LastProbeTsUnix, bool LastCallWasError);

/// <summary>能動的なプローブ 1 回の観測。LoadedModelsKnown が false は、一覧を取れない（空とは区別する）。</summary>
public sealed record ProbeObservation(bool Online, IReadOnlyList<string> LoadedModels, long TsUnix, bool LoadedModelsKnown = true);

/// <summary>プロバイダの疎通の状態を持つプロセス内の台帳。実際の呼び出しの成否と能動的なポーリングの両方を受ける。</summary>
public sealed class ProviderHealthRegistry
{
    private sealed class Entry
    {
        public bool? Online;
        public long LastCallOkTsUnix;
        public long LastCallErrorTsUnix;
        public string? LastCallError;
        public long LastProbeTsUnix;
        public bool LastCallWasError;

        public bool ErrorWasUnreachable;

        public long LastWolSentTsUnix;
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _entries = [];
    /// <summary>購読者ごとのチャンネル。判定は連続回数を数えるので、中間の観測を落とさないように数件を持つ。</summary>
    private readonly Dictionary<string, List<Channel<ProbeObservation>>> _subscribers = [];

    private Entry GetOrAdd(string provider)
    {
        if (!_entries.TryGetValue(provider, out var entry))
        {
            entry = new Entry();
            _entries[provider] = entry;
        }
        return entry;
    }

    /// <summary>呼び出しの成功を記録する。</summary>
    public void ReportCallOk(string provider, long nowUnix)
    {
        lock (_lock)
        {
            var entry = GetOrAdd(provider);
            entry.Online = true;
            entry.LastCallOkTsUnix = nowUnix;
            entry.LastCallWasError = false;
        }
    }

    /// <summary>呼び出しの失敗を記録する。reachable が false なら到達できていない。</summary>
    public void ReportCallError(string provider, long nowUnix, string message, bool reachable)
    {
        lock (_lock)
        {
            var entry = GetOrAdd(provider);
            entry.Online = reachable;
            entry.LastCallErrorTsUnix = nowUnix;
            entry.LastCallError = message;
            entry.LastCallWasError = true;
            entry.ErrorWasUnreachable = !reachable;
        }
    }

    /// <summary>最初のトークンの到着を記録し、エラーの状態を解く。</summary>
    public void ReportFirstToken(string provider)
    {
        lock (_lock)
        {
            var entry = GetOrAdd(provider);
            entry.Online = true;
            entry.LastCallWasError = false;
        }
    }

    /// <summary>応答はあったが待ち切れずに打ち切った呼び出しを記録する。遅いだけなので Red にはしない。</summary>
    public void ReportCallSlow(string provider, long nowUnix, string message)
    {
        lock (_lock)
        {
            var entry = GetOrAdd(provider);
            entry.Online = true;
            entry.LastCallErrorTsUnix = nowUnix;
            entry.LastCallError = message;
            entry.LastCallWasError = false;
        }
    }

    /// <summary>プローブの結果を記録する。プローブの失敗は Red の根拠にしない。</summary>
    public void ReportProbe(string provider, bool online, long nowUnix, string? error = null)
    {
        lock (_lock)
        {
            var entry = GetOrAdd(provider);
            entry.Online = online;
            entry.LastProbeTsUnix = nowUnix;

            // 到達できなかったことが原因の Red は、プローブの生存確認で解く。
            if (online && entry.LastCallWasError && entry.ErrorWasUnreachable)
                entry.LastCallWasError = false;
        }
    }

    /// <summary>購読チャンネルの容量。</summary>
    public const int SubscriberChannelCapacity = 4;

    /// <summary>プロバイダの観測を購読する。戻り値の破棄で解除する。</summary>
    public IDisposable Subscribe(string providerName, out ChannelReader<ProbeObservation> reader)
    {
        var channel = Channel.CreateBounded<ProbeObservation>(
            new BoundedChannelOptions(SubscriberChannelCapacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = false });
        lock (_lock)
        {
            if (!_subscribers.TryGetValue(providerName, out var list))
                _subscribers[providerName] = list = [];
            list.Add(channel);
        }
        reader = channel.Reader;
        return new Subscription(this, providerName, channel);
    }

    /// <summary>観測を全購読者へ送る。</summary>
    public void PublishProbe(string providerName, ProbeObservation obs)
    {
        lock (_lock)
        {
            if (_subscribers.TryGetValue(providerName, out var list))
                foreach (var channel in list)
                    channel.Writer.TryWrite(obs);
        }
    }

    private sealed class Subscription(ProviderHealthRegistry registry, string providerName, Channel<ProbeObservation> channel) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            lock (registry._lock)
            {
                if (registry._subscribers.TryGetValue(providerName, out var list))
                {
                    list.Remove(channel);
                    if (list.Count == 0)
                        registry._subscribers.Remove(providerName);
                }
            }
            channel.Writer.TryComplete();
        }
    }

    /// <summary>前回の WOL の送信から minIntervalSeconds 以上経っていれば、時刻を記録して true を返す。</summary>
    public bool TryMarkWolSent(string provider, long nowUnix, long minIntervalSeconds)
    {
        lock (_lock)
        {
            var entry = GetOrAdd(provider);
            if (nowUnix - entry.LastWolSentTsUnix < minIntervalSeconds)
                return false;
            entry.LastWolSentTsUnix = nowUnix;
            return true;
        }
    }

    /// <summary>現在の状態の写しを返す。</summary>
    public IReadOnlyDictionary<string, ProviderHealthSnapshot> Snapshot()
    {
        lock (_lock)
        {
            return _entries.ToDictionary(
                kv => kv.Key,
                kv => new ProviderHealthSnapshot(
                    kv.Value.Online, kv.Value.LastCallOkTsUnix, kv.Value.LastCallErrorTsUnix, kv.Value.LastCallError, kv.Value.LastProbeTsUnix, kv.Value.LastCallWasError));
        }
    }
}
