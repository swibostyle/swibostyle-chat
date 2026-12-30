using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmRouterContextTokensTests
{
    private sealed class ProbingClient(int? probed) : ILlmClient, IModelContextProbe
    {
        public int ProbeCalls;
        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages, IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
            => Task.FromResult(new LlmChatResult("ok", [], "stop"));
        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<int?> GetModelContextTokensAsync(LlmProviderConfig provider, string model, CancellationToken ct = default)
        {
            ProbeCalls++;
            return Task.FromResult(probed);
        }
    }

    private static LlmRouter Router(ILlmClient client, int? contextTokens)
    {
        var registry = new LlmProviderRegistry();
        registry.ReplaceAll([new LlmProviderConfig(1, "fake", LlmProviderKind.Ollama, "http://x/v1", null, 0,
            [new LlmModelInfo("m", false, ContextTokens: contextTokens)])]);
        return new LlmRouter(registry, client);
    }

    [Fact]
    public async Task Set_value_wins_and_does_not_probe()
    {
        var client = new ProbingClient(probed: 32768);
        var ctx = await Router(client, contextTokens: 4096).ResolveContextTokensAsync("fake", "m");
        Assert.Equal(4096, ctx);
        Assert.Equal(0, client.ProbeCalls);
    }

    [Fact]
    public async Task Unset_probes_the_api()
    {
        var client = new ProbingClient(probed: 32768);
        var ctx = await Router(client, contextTokens: null).ResolveContextTokensAsync("fake", "m");
        Assert.Equal(32768, ctx);
        Assert.Equal(1, client.ProbeCalls);
    }

    [Fact]
    public async Task Unset_and_probe_fails_returns_null_for_default_fallback()
    {
        var client = new ProbingClient(probed: null);
        var ctx = await Router(client, contextTokens: null).ResolveContextTokensAsync("fake", "m");
        Assert.Null(ctx);
    }

    [Fact]
    public async Task Unknown_provider_returns_null()
    {
        var client = new ProbingClient(probed: 32768);
        Assert.Null(await Router(client, contextTokens: 4096).ResolveContextTokensAsync("nope", "m"));
        Assert.Equal(0, client.ProbeCalls);
    }
}
