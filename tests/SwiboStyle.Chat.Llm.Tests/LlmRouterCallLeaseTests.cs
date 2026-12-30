using System.Net.Http;
using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmRouterCallLeaseTests
{
    private static readonly IReadOnlyList<LlmChatMessage> Msg = [new("user", "hi")];

    private sealed class ScriptedClient(string? failProvider = null, string? gateProvider = null) : ILlmClient
    {
        public readonly TaskCompletionSource GateStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<string> _calls = [];
        public IReadOnlyList<string> Calls { get { lock (_calls) return _calls.ToList(); } }

        public async Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        {
            lock (_calls)
                _calls.Add(provider.Name);
            if (provider.Name == failProvider)
                throw new HttpRequestException("down");
            if (provider.Name == gateProvider)
            {
                GateStarted.TrySetResult();
                await Gate.Task;
            }
            return new LlmChatResult("ok", [], "stop");
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private static LlmProviderConfig Provider(int id, string name, int priority, LlmProviderKind kind = LlmProviderKind.Ollama)
        => new(id, name, kind, "http://x/v1", null, priority, [new LlmModelInfo("m", false)]);

    private static LlmProviderRegistry Registry(params LlmProviderConfig[] providers)
    {
        var registry = new LlmProviderRegistry();
        registry.ReplaceAll(providers);
        return registry;
    }

    private static IReadOnlyDictionary<string, ProviderSlotConfig> Configs(params (string Name, int Max, bool Bg)[] entries)
        => entries.ToDictionary(e => e.Name, e => new ProviderSlotConfig(e.Max, e.Bg));

    [Fact]
    public async Task フォールバック呼び出しはコールリースで入場管理に映る()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(("A", 1, true), ("B", 1, true)));
        var client = new ScriptedClient(failProvider: "A", gateProvider: "B");
        var router = new LlmRouter(Registry(Provider(1, "A", 10), Provider(2, "B", 5)), client, leasePool: pool);

        var chatTask = router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal, leasedProvider: "A");
        await client.GateStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var turnTask = pool.AcquireAsync(WorkTier.Medium, ["B"], actorKey: null, CancellationToken.None);
        Assert.False(turnTask.IsCompleted);

        client.Gate.TrySetResult();
        var turn = await chatTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("B", turn.ProviderName);

        var lease = await turnTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("B", lease.ProviderName);
        await lease.DisposeAsync();
    }

    [Fact]
    public async Task リース済みプロバイダへの呼び出しはコールリースを取らない()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(("floor", 1, false)));
        var turnLease = await pool.AcquireAsync(WorkTier.Medium, ["floor"], actorKey: 1, CancellationToken.None);

        var client = new ScriptedClient();
        var router = new LlmRouter(Registry(Provider(1, "floor", 0, LlmProviderKind.Local)), client, leasePool: pool);

        var turn = await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal, leasedProvider: "floor")
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("floor", turn.ProviderName);
        await turnLease.DisposeAsync();
    }

    [Fact]
    public async Task アンビエントのリース文脈では自分のリース先にコールリースを取らない()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(("floor", 1, false)));
        var turnLease = await pool.AcquireAsync(WorkTier.Medium, ["floor"], actorKey: 1, CancellationToken.None);

        var client = new ScriptedClient();
        var router = new LlmRouter(Registry(Provider(1, "floor", 0, LlmProviderKind.Local)), client, leasePool: pool);

        using (ProviderLeaseScope.Enter("floor"))
        {
            var turn = await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal)
                .WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("floor", turn.ProviderName);
        }
        await turnLease.DisposeAsync();
    }

    [Fact]
    public async Task 床へのフォールバックは実スロットの空きを待つ()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(("floor", 1, false)));
        var holding = pool.BeginCall("floor");

        var client = new ScriptedClient();
        var router = new LlmRouter(Registry(Provider(1, "floor", 0, LlmProviderKind.Local)), client, leasePool: pool);

        var chatTask = router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal);
        await Task.Delay(100);
        Assert.Empty(client.Calls);

        await holding.DisposeAsync();
        var turn = await chatTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("floor", turn.ProviderName);
        Assert.Equal(["floor"], client.Calls);
    }

    [Fact]
    public async Task Lowは床を呼ばず候補から外す()
    {
        var pool = new ProviderLeasePool();
        pool.UpdateProviders(Configs(("A", 1, true), ("floor", 1, false)));
        var client = new ScriptedClient(failProvider: "A");
        var router = new LlmRouter(Registry(Provider(1, "A", 10), Provider(2, "floor", 0, LlmProviderKind.Local)), client, leasePool: pool);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal, tier: WorkTier.Low));
        Assert.Equal(["A"], client.Calls);

        var turn = await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal, tier: WorkTier.Medium);
        Assert.Equal("floor", turn.ProviderName);
    }

    [Fact]
    public async Task プール未配線なら従来どおり動く()
    {
        var client = new ScriptedClient(failProvider: "A");
        var router = new LlmRouter(Registry(Provider(1, "A", 10), Provider(2, "B", 5)), client);

        var turn = await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal, leasedProvider: "A");
        Assert.Equal("B", turn.ProviderName);
    }
}
