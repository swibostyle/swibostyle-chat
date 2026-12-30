using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmRouterPreferenceTests
{
    private sealed class CapturingClient : ILlmClient
    {
        public List<(string Provider, string Model)> Calls { get; } = [];
        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        {
            Calls.Add((provider.Name, model));
            return Task.FromResult(new LlmChatResult("ok", [], "stop"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private static (LlmRouter Router, CapturingClient Client) NewRouter()
    {
        var registry = new LlmProviderRegistry();
        registry.ReplaceAll(
        [
            new LlmProviderConfig(1, "local", LlmProviderKind.Ollama, "http://x/v1", null, 0,
                [new LlmModelInfo("gemma-text", false, 1), new LlmModelInfo("gemma-vl", true, 2)]),
        ]);
        var client = new CapturingClient();
        return (new LlmRouter(registry, client), client);
    }

    private static readonly IReadOnlyList<LlmChatMessage> Msg = [new("user", "hi")];

    [Fact]
    public async Task 通常モード_テキストは最下位_vision要求はvision対応へ自動切替()
    {
        var (router, client) = NewRouter();

        await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal);
        Assert.Equal(("local", "gemma-text"), client.Calls[^1]);

        await router.ChatAsync(Msg, null, requireVision: true, RoutingMode.Normal);
        Assert.Equal(("local", "gemma-vl"), client.Calls[^1]);
    }

    [Fact]
    public async Task ピン未解決ならレジストリ既定にフォールバックする()
    {
        var (router, client) = NewRouter();

        await router.ChatAsync(Msg, null, requireVision: true, RoutingMode.Normal,
            preferredModel: "x", preferredProvider: "unknown-provider");
        Assert.Equal(("local", "gemma-vl"), client.Calls[^1]);
    }

    [Fact]
    public async Task 選好なしはレジストリ既定_テキストは最下位()
    {
        var (router, client) = NewRouter();
        await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal);
        Assert.Equal(("local", "gemma-text"), client.Calls[^1]);
    }

    private sealed class FailFirstClient(string failProvider) : ILlmClient
    {
        public List<(string Provider, string Model)> Calls { get; } = [];
        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        {
            Calls.Add((provider.Name, model));
            if (provider.Name == failProvider)
                throw new HttpRequestException("down");
            return Task.FromResult(new LlmChatResult("ok", [], "stop"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private static LlmProviderRegistry TwoProviderRegistry()
    {
        var registry = new LlmProviderRegistry();
        registry.ReplaceAll(
        [
            new LlmProviderConfig(1, "A", LlmProviderKind.Ollama, "http://a/v1", null, 10, [new LlmModelInfo("m", false)]),
            new LlmProviderConfig(2, "B", LlmProviderKind.Ollama, "http://b/v1", null, 5, [new LlmModelInfo("m", false)]),
        ]);
        return registry;
    }

    [Fact]
    public async Task リース済みプロバイダを最初に試す()
    {
        var client = new CapturingClient();
        var router = new LlmRouter(TwoProviderRegistry(), client);

        await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal, leasedProvider: "B");
        Assert.Equal(("B", "m"), client.Calls[^1]);
    }

    [Fact]
    public async Task リース先が落ちていれば既定チェーンへフォールバックする()
    {
        var client = new FailFirstClient("B");
        var router = new LlmRouter(TwoProviderRegistry(), client);

        var turn = await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal, leasedProvider: "B");
        Assert.Equal(["B", "A"], client.Calls.Select(c => c.Provider).ToList());
        Assert.Equal("A", turn.ProviderName);
    }
}
