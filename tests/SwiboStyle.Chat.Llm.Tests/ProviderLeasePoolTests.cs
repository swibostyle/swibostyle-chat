using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class ProviderLeasePoolTests
{
    private static IReadOnlyDictionary<string, ProviderSlotConfig> Configs(int maxConcurrent, bool acceptsBackground = true)
        => new Dictionary<string, ProviderSlotConfig>
        {
            ["a"] = new ProviderSlotConfig(maxConcurrent, acceptsBackground),
        };

    [Fact]
    public async Task 空きがあれば即座に完了する()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(1));

        var leaseTask = pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: null, CancellationToken.None);

        Assert.True(leaseTask.IsCompletedSuccessfully);
        var lease = await leaseTask;
        Assert.Equal("a", lease.ProviderName);
    }

    [Fact]
    public async Task 塞がっていれば未完了でDisposeで完了する()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(1));

        var first = await pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: null, CancellationToken.None);
        var secondTask = pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: null, CancellationToken.None);

        Assert.False(secondTask.IsCompleted);

        await first.DisposeAsync();

        var second = await secondTask;
        Assert.Equal("a", second.ProviderName);
    }

    [Fact]
    public async Task キャンセルした待機者には付与されず後続へ回る()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(1));

        var first = await pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: null, CancellationToken.None);

        using var cts = new CancellationTokenSource();
        var canceledTask = pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: null, cts.Token);
        var thirdTask = pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: null, CancellationToken.None);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledTask);

        Assert.False(thirdTask.IsCompleted);

        await first.DisposeAsync();

        var third = await thirdTask;
        Assert.Equal("a", third.ProviderName);
    }

    [Fact]
    public async Task UpdateProvidersでMaxConcurrentが増えたら待機者に付与される()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(1));

        var first = await pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: null, CancellationToken.None);
        var secondTask = pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: null, CancellationToken.None);

        Assert.False(secondTask.IsCompleted);

        pool.UpdateProviders(Configs(2));

        var second = await secondTask;
        Assert.Equal("a", second.ProviderName);

        await first.DisposeAsync();
        await first.DisposeAsync();
    }

    [Fact]
    public async Task 同一ActorKeyの2待機者は同時に付与されず先行のDispose後に後続が付与される()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(maxConcurrent: 5));

        var first = await pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: 1, CancellationToken.None);
        var secondTask = pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: 1, CancellationToken.None);

        Assert.False(secondTask.IsCompleted);

        await first.DisposeAsync();

        var second = await secondTask;
        Assert.Equal("a", second.ProviderName);
        await second.DisposeAsync();
    }

    [Fact]
    public async Task 同一ActorKeyがbusyでも別Actorの下位待機者は空きスロットを使える()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(maxConcurrent: 2));

        var first = await pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: 1, CancellationToken.None);
        var otherActorTask = pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: 2, CancellationToken.None);

        Assert.True(otherActorTask.IsCompletedSuccessfully);
        var otherActor = await otherActorTask;

        await first.DisposeAsync();
        await otherActor.DisposeAsync();
    }

    [Fact]
    public async Task ActorKeyがnullのタスクは排他対象外で同時に複数付与されうる()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(maxConcurrent: 2));

        var firstTask = pool.AcquireAsync(WorkTier.Low, ["a"], actorKey: null, CancellationToken.None);
        var secondTask = pool.AcquireAsync(WorkTier.Low, ["a"], actorKey: null, CancellationToken.None);

        Assert.True(firstTask.IsCompletedSuccessfully);
        Assert.True(secondTask.IsCompletedSuccessfully);

        var first = await firstTask;
        var second = await secondTask;
        await first.DisposeAsync();
        await second.DisposeAsync();
    }

    [Fact]
    public async Task 設定に無いプロバイダは待たずに付与される()
    {
        var pool = new ProviderLeasePool();

        var leaseTask = pool.AcquireAsync(WorkTier.Medium, ["ghost"], actorKey: null, CancellationToken.None);

        Assert.True(leaseTask.IsCompletedSuccessfully);
        var lease = await leaseTask;
        Assert.Equal("ghost", lease.ProviderName);
        await lease.DisposeAsync();
    }

    [Fact]
    public async Task Lowで背景タスクを受ける候補が無ければ待たずに弾く()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(1, acceptsBackground: false));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => pool.AcquireAsync(WorkTier.Low, ["a"], actorKey: null, CancellationToken.None));

        var lease = await pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: null, CancellationToken.None);
        await lease.DisposeAsync();
    }

    [Fact]
    public async Task 設定差し替えで恒久的に付与不可へ転じた待機者は弾かれる()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(1, acceptsBackground: true));

        var blocker = await pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: null, CancellationToken.None);
        var lowTask = pool.AcquireAsync(WorkTier.Low, ["a"], actorKey: null, CancellationToken.None);
        Assert.False(lowTask.IsCompleted);

        pool.UpdateProviders(Configs(1, acceptsBackground: false));

        await Assert.ThrowsAsync<InvalidOperationException>(() => lowTask);
        await blocker.DisposeAsync();
    }

    [Fact]
    public async Task BeginCallは待たずに数えLeaseGrantingには満杯として映る()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(1));

        var call = pool.BeginCall("a");
        var turnTask = pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: null, CancellationToken.None);

        Assert.False(turnTask.IsCompleted);

        await call.DisposeAsync();

        var turn = await turnTask;
        Assert.Equal("a", turn.ProviderName);
        await turn.DisposeAsync();
    }

    [Fact]
    public async Task BeginCallは満杯でもブロックしない_全返却まで空きは戻らない()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(1));

        var turn = await pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: null, CancellationToken.None);
        var call = pool.BeginCall("a");

        var waitingTask = pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: null, CancellationToken.None);

        await turn.DisposeAsync();
        await Task.Delay(50);
        Assert.False(waitingTask.IsCompleted);

        await call.DisposeAsync();
        var granted = await waitingTask;
        await granted.DisposeAsync();
    }

    [Fact]
    public async Task Snapshotはターンリース付与中のActorKeyとTierを写す()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(maxConcurrent: 2));

        var lease = await pool.AcquireAsync(WorkTier.High, ["a"], actorKey: 7, CancellationToken.None);

        var snap = pool.Snapshot();
        Assert.True(snap.Providers.ContainsKey("a"));
        var status = snap.Providers["a"];
        Assert.Equal(1, status.Used);
        Assert.Equal(2, status.Max);
        var active = Assert.Single(status.Active);
        Assert.Equal(7, active.ActorKey);
        Assert.Equal(WorkTier.High, active.Tier);
        Assert.Empty(snap.Pending);

        await lease.DisposeAsync();

        var afterDispose = pool.Snapshot();
        Assert.Equal(0, afterDispose.Providers["a"].Used);
        Assert.Empty(afterDispose.Providers["a"].Active);
    }

    [Fact]
    public void SnapshotはBeginCallのコールリースをActorKeyTierともnullで写す()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(maxConcurrent: 1));

        var call = pool.BeginCall("a");

        var snap = pool.Snapshot();
        var active = Assert.Single(snap.Providers["a"].Active);
        Assert.Null(active.ActorKey);
        Assert.Null(active.Tier);
        Assert.True(active.Fallback);

        _ = call;
    }

    [Fact]
    public async Task BeginCallの表示用Actorは写るが排他には加わらず解放でも排他を外さない()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(new Dictionary<string, ProviderSlotConfig>
        {
            ["a"] = new(1, true),
            ["b"] = new(1, true),
        });

        var turn = await pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: 7, CancellationToken.None);
        var call = pool.BeginCall("b", displayActorKey: 7);

        var active = Assert.Single(pool.Snapshot().Providers["b"].Active);
        Assert.Equal(7, active.ActorKey);
        Assert.Null(active.Tier);
        Assert.True(active.Fallback);

        await call.DisposeAsync();
        Assert.Empty(pool.Snapshot().Providers["b"].Active);

        var rival = pool.AcquireAsync(WorkTier.Medium, ["b"], actorKey: 7, CancellationToken.None);
        await Task.Delay(50);
        Assert.False(rival.IsCompleted);

        await turn.DisposeAsync();
        var granted = await rival;
        await granted.DisposeAsync();
    }

    [Fact]
    public async Task 床取得の表示用Actorは写るが排他に加わらない()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(new Dictionary<string, ProviderSlotConfig>
        {
            ["a"] = new(1, true),
            ["floor"] = new(1, false),
        });

        var turn = await pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: 7, CancellationToken.None);
        var floor = await pool.AcquireAsync(WorkTier.Medium, ["floor"], actorKey: null, CancellationToken.None, displayActorKey: 7);

        var active = Assert.Single(pool.Snapshot().Providers["floor"].Active);
        Assert.Equal(7, active.ActorKey);
        Assert.Equal(WorkTier.Medium, active.Tier);
        Assert.True(active.Fallback);

        await floor.DisposeAsync();
        Assert.Empty(pool.Snapshot().Providers["floor"].Active);

        var rival = pool.AcquireAsync(WorkTier.Medium, ["floor"], actorKey: 7, CancellationToken.None);
        await Task.Delay(50);
        Assert.False(rival.IsCompleted);

        await turn.DisposeAsync();
        var granted = await rival;
        await granted.DisposeAsync();
    }

    [Fact]
    public async Task Snapshotは待機者の候補とTierとActorKeyを写す()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(maxConcurrent: 1));

        var blocker = await pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: 1, CancellationToken.None);
        var waitingTask = pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: 2, CancellationToken.None);

        var snap = pool.Snapshot();
        var pending = Assert.Single(snap.Pending);
        Assert.Equal(WorkTier.Medium, pending.Tier);
        Assert.Equal(2, pending.ActorKey);
        Assert.Equal(["a"], pending.Candidates);

        await blocker.DisposeAsync();
        var granted = await waitingTask;
        await granted.DisposeAsync();
    }

    [Fact]
    public async Task キャンセル済みトークンではスロットを消費しない()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(maxConcurrent: 1));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: 1, cts.Token));

        var lease = await pool.AcquireAsync(WorkTier.Medium, ["a"], actorKey: 1, CancellationToken.None);
        Assert.Equal("a", lease.ProviderName);
        await lease.DisposeAsync();
    }
}
