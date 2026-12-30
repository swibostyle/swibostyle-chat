using System.Collections.Concurrent;

namespace SwiboStyle.Chat.Agents;

/// <summary>参加者ごとの直列化の門（プロセス内）。「同じものが無いか調べて、作る」を、一意の制約を張れない内容でも重複させない。</summary>
public static class RequestGate
{
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> Gates = new();

    /// <summary>門に入る。返り値を Dispose するまで、同じ参加者の次の呼び出しは待つ。</summary>
    public static async Task<IDisposable> EnterAsync(int actorId, CancellationToken ct = default)
    {
        var gate = Gates.GetOrAdd(actorId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        return new Releaser(gate);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                gate.Release();
        }
    }
}
