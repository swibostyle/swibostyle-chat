using SwiboStyle.Chat.Llm;
using SwiboStyle.Chat.Llm.Health;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmRouterHealthOrderingTests
{
    private sealed class CapturingClient : ILlmClient
    {
        public List<string> Calls { get; } = [];
        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        {
            Calls.Add(provider.Name);
            return Task.FromResult(new LlmChatResult("ok", [], "stop"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private static readonly IReadOnlyList<LlmChatMessage> Msg = [new("user", "hi")];
    private static readonly DateTimeOffset Noon = new(2026, 7, 23, 12, 0, 0, TimeSpan.Zero);

    private static LlmProviderRegistry Registry()
    {
        var r = new LlmProviderRegistry();
        r.ReplaceAll(
        [
            new LlmProviderConfig(1, "A", LlmProviderKind.Ollama, "http://a/v1", null, 10, [new LlmModelInfo("m", false)]),
            new LlmProviderConfig(2, "B", LlmProviderKind.Ollama, "http://b/v1", null, 5, [new LlmModelInfo("m", false)]),
        ]);
        return r;
    }

    [Fact]
    public async Task Red台帳のプロバイダはGreenの後ろに並ぶ()
    {
        var client = new CapturingClient();
        var health = new ProviderHealthRegistry();
        var clock = new FixedTimeProvider(Noon);
        var nowUnix = Noon.ToUnixTimeSeconds();
        health.ReportCallError("A", nowUnix, "boom", reachable: true);
        health.ReportCallOk("B", nowUnix);

        var router = new LlmRouter(Registry(), client, timeProvider: clock, health: health);

        var turn = await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal);

        Assert.Equal("B", client.Calls[0]);
        Assert.Equal("B", turn.ProviderName);
    }

    [Fact]
    public async Task 全候補Redでも全滅せず試行される()
    {
        var client = new CapturingClient();
        var health = new ProviderHealthRegistry();
        var clock = new FixedTimeProvider(Noon);
        var nowUnix = Noon.ToUnixTimeSeconds();
        health.ReportCallError("A", nowUnix, "boom", reachable: true);
        health.ReportCallError("B", nowUnix, "boom", reachable: true);

        var router = new LlmRouter(Registry(), client, timeProvider: clock, health: health);

        var turn = await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal);

        Assert.NotEmpty(client.Calls);
        Assert.Contains(turn.ProviderName, new[] { "A", "B" });
    }

    [Fact]
    public async Task ピンはRedでもヘルスソートに追い越されず先頭のまま()
    {
        var client = new CapturingClient();
        var health = new ProviderHealthRegistry();
        var clock = new FixedTimeProvider(Noon);
        var nowUnix = Noon.ToUnixTimeSeconds();
        health.ReportCallError("A", nowUnix, "boom", reachable: true);
        health.ReportCallOk("B", nowUnix);

        var router = new LlmRouter(Registry(), client, timeProvider: clock, health: health);

        var turn = await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal, preferredProvider: "A");

        Assert.Equal("A", client.Calls[0]);
        Assert.Equal("A", turn.ProviderName);
    }

    [Fact]
    public void HasVisionCandidateはフォールバック鎖込みで判定できる()
    {
        var r = new LlmProviderRegistry();
        r.ReplaceAll(
        [
            new LlmProviderConfig(1, "text", LlmProviderKind.Ollama, "http://t/v1", null, 10, [new LlmModelInfo("m", false)]),
            new LlmProviderConfig(2, "vis", LlmProviderKind.Ollama, "http://v/v1", null, 5, [new LlmModelInfo("mv", true)]),
        ]);
        var router = new LlmRouter(r, new CapturingClient());

        Assert.False(router.HasVisionCandidate("text"));
        Assert.True(router.HasVisionCandidate(RoutingMode.Normal, "text"));
        Assert.True(router.HasVisionCandidate(RoutingMode.Prefer, "text"));
        Assert.False(router.HasVisionCandidate(RoutingMode.Force, "text"));
    }

    [Fact]
    public async Task health未注入なら並べ替えなし()
    {
        var client = new CapturingClient();
        var router = new LlmRouter(Registry(), client);

        var turn = await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal);

        Assert.Equal("A", client.Calls[0]);
        Assert.Equal("A", turn.ProviderName);
    }
}
