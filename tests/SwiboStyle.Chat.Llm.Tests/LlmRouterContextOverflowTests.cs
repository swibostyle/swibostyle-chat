using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmRouterContextOverflowTests
{
    private static LlmProviderConfig Provider(int id, string name, int priority) =>
        new(id, name, LlmProviderKind.Ollama, $"http://h{id}/v1", null, priority, [new LlmModelInfo("m", false)]);

    private static LlmProviderConfig LocalFloor(int id, string name, int priority) =>
        new(id, name, LlmProviderKind.Local, "inproc://local", null, priority, [new LlmModelInfo("m", false)]);

    private static readonly IReadOnlyList<LlmChatMessage> Msg = [new("user", "hi")];

    private sealed class ScriptedClient(Dictionary<string, Exception?> script) : ILlmClient
    {
        public List<string> Calls { get; } = [];
        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        {
            Calls.Add(provider.Name);
            if (script.TryGetValue(provider.Name, out var ex) && ex is not null)
                throw ex;
            return Task.FromResult(new LlmChatResult("ok", [], "stop"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private static LlmRouter Router(ILlmClient client, params LlmProviderConfig[] providers)
    {
        var reg = new LlmProviderRegistry();
        reg.ReplaceAll(providers);
        return new LlmRouter(reg, client);
    }

    private static bool ChainHasContextOverflow(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is LlmRequestException { Kind: LlmFailureKind.ContextOverflow })
                return true;
        return false;
    }

    [Fact]
    public async Task Overflow_signal_survives_a_later_reachability_failure()
    {
        var client = new ScriptedClient(new()
        {
            ["high"] = new LlmRequestException("llama_decode failed: 'NoKvSlot'", LlmFailureKind.ContextOverflow),
            ["low"] = new LlmRequestException("無反応", LlmFailureKind.Idle),
        });
        var router = Router(client, Provider(1, "high", 10), Provider(2, "low", 0));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => router.ChatAsync(Msg));

        Assert.Equal(["high", "low"], client.Calls);
        Assert.True(ChainHasContextOverflow(ex));
    }

    [Fact]
    public async Task A_larger_fallback_that_succeeds_returns_without_error()
    {
        var client = new ScriptedClient(new()
        {
            ["high"] = new LlmRequestException("NoKvSlot", LlmFailureKind.ContextOverflow),
            ["low"] = null,
        });
        var router = Router(client, Provider(1, "high", 10), Provider(2, "low", 0));

        var turn = await router.ChatAsync(Msg);

        Assert.Equal("low", turn.ProviderName);
        Assert.Equal("ok", turn.Result.Content);
    }

    [Fact]
    public async Task Context_overflow_does_not_silently_demote_to_the_in_process_floor()
    {
        var client = new ScriptedClient(new()
        {
            ["gpu"] = new LlmRequestException("llama_decode failed: 'NoKvSlot'", LlmFailureKind.ContextOverflow),
            ["floor"] = null,
        });
        var router = Router(client, Provider(1, "gpu", 10), LocalFloor(2, "floor", -1_000_000));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => router.ChatAsync(Msg));

        Assert.Equal(["gpu"], client.Calls);
        Assert.True(ChainHasContextOverflow(ex));
    }

    [Fact]
    public async Task In_process_floor_still_catches_a_reachability_failure()
    {
        var client = new ScriptedClient(new()
        {
            ["gpu"] = new LlmRequestException("無反応", LlmFailureKind.Idle),
            ["floor"] = null,
        });
        var router = Router(client, Provider(1, "gpu", 10), LocalFloor(2, "floor", -1_000_000));

        var turn = await router.ChatAsync(Msg);

        Assert.Equal(["gpu", "floor"], client.Calls);
        Assert.Equal("floor", turn.ProviderName);
    }

    [Fact]
    public async Task In_process_floor_is_tried_when_it_is_the_only_candidate()
    {
        var client = new ScriptedClient(new() { ["floor"] = null });
        var router = Router(client, LocalFloor(1, "floor", -1_000_000));

        var turn = await router.ChatAsync(Msg);

        Assert.Equal(["floor"], client.Calls);
        Assert.Equal("floor", turn.ProviderName);
    }
}
