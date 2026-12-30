using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmRouterPinFallbackTests
{
    private sealed class FailingProviderClient(string failProvider) : ILlmClient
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

    private static readonly IReadOnlyList<LlmChatMessage> Msg = [new("user", "hi")];

    private static LlmProviderRegistry TwoProviderRegistry()
    {
        var r = new LlmProviderRegistry();
        r.ReplaceAll(
        [
            new LlmProviderConfig(1, "pinned", LlmProviderKind.Ollama, "http://pinned/v1", null, 100, [new LlmModelInfo("m", false)]),
            new LlmProviderConfig(2, "fallback", LlmProviderKind.Ollama, "http://fallback/v1", null, 10, [new LlmModelInfo("m", false)]),
        ]);
        return r;
    }

    [Fact]
    public async Task ピン先が失敗すると既定チェーンの次プロバイダで成功する()
    {
        var client = new FailingProviderClient("pinned");
        var router = new LlmRouter(TwoProviderRegistry(), client);

        var turn = await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal, preferredProvider: "pinned");

        Assert.Equal(["pinned", "fallback"], client.Calls.Select(c => c.Provider).ToList());
        Assert.Equal("fallback", turn.ProviderName);
        var attempt = Assert.Single(turn.Attempts!).ToString();
        Assert.StartsWith("pinned/m: ", attempt);
        Assert.Contains("down", attempt);
    }

    [Fact]
    public async Task 先頭候補がそのまま答えたら試行の列は空()
    {
        var client = new FailingProviderClient("nobody");
        var router = new LlmRouter(TwoProviderRegistry(), client);

        var turn = await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal, preferredProvider: "pinned");

        Assert.Equal("pinned", turn.ProviderName);
        Assert.Null(turn.Attempts);
    }

    [Fact]
    public async Task Forceモードではピン失敗でもフォールバックしない()
    {
        var client = new FailingProviderClient("pinned");
        var router = new LlmRouter(TwoProviderRegistry(), client);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Force, preferredProvider: "pinned"));

        Assert.Equal(["pinned"], client.Calls.Select(c => c.Provider).ToList());
    }

    [Fact]
    public async Task ピンからのフォールバックで除外プロバイダは呼ばれない()
    {
        var registry = new LlmProviderRegistry();
        registry.ReplaceAll(
        [
            new LlmProviderConfig(1, "pinned", LlmProviderKind.Ollama, "http://pinned/v1", null, 100, [new LlmModelInfo("m", false)]),
            new LlmProviderConfig(2, "expert", LlmProviderKind.OpenAi, "https://expert/v1", "k", 200, [new LlmModelInfo("gpt", false)],
                ExcludeFromDefaultRouting: true),
        ]);
        var client = new FailingProviderClient("pinned");
        var router = new LlmRouter(registry, client);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal, preferredProvider: "pinned"));

        Assert.DoesNotContain("expert", client.Calls.Select(c => c.Provider));
        Assert.Equal(["pinned"], client.Calls.Select(c => c.Provider).ToList());
    }
}
