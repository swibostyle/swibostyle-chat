using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmRoutingModeTests
{
    private sealed class CapturingClient(string? failOn = null) : ILlmClient
    {
        public List<(string Provider, string Model)> Calls { get; } = [];
        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        {
            Calls.Add((provider.Name, model));
            if (model == failOn)
                throw new LlmRequestException("boom");
            return Task.FromResult(new LlmChatResult("ok", [], "stop"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class FakeProbe(Dictionary<string, string[]> loaded) : ILoadedModelProbe
    {
        public Task<IReadOnlySet<string>> GetLoadedAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(loaded.GetValueOrDefault(provider.Name, [])));
    }

    private static readonly IReadOnlyList<LlmChatMessage> Msg = [new("user", "hi")];

    private static LlmProviderRegistry Reg()
    {
        var r = new LlmProviderRegistry();
        r.ReplaceAll(
        [
            new LlmProviderConfig(1, "main", LlmProviderKind.Ollama, "http://main/v1", null, 10,
                [new LlmModelInfo("light", false, 1), new LlmModelInfo("heavy", false, 3)]),
            new LlmProviderConfig(2, "edge", LlmProviderKind.Ollama, "http://edge/v1", null, 0,
                [new LlmModelInfo("light", false, 1), new LlmModelInfo("special", false, 5)]),
        ]);
        return r;
    }

    [Fact]
    public async Task 優先_選好モデルをそれを持つサーバへ押し通す()
    {
        var client = new CapturingClient();
        var router = new LlmRouter(Reg(), client);
        await router.ChatAsync(Msg, null, false, RoutingMode.Prefer, preferredModel: "special");
        Assert.Equal(("edge", "special"), client.Calls[^1]);
    }

    [Fact]
    public async Task 優先_選好空欄は各サーバの最良をサーバ優先度順で()
    {
        var client = new CapturingClient();
        var router = new LlmRouter(Reg(), client);
        await router.ChatAsync(Msg, null, false, RoutingMode.Prefer);
        Assert.Equal(("main", "heavy"), client.Calls[^1]);
    }

    [Fact]
    public async Task 優先_全サーバで選好不可なら通常モードへ移行()
    {
        var client = new CapturingClient();
        var router = new LlmRouter(Reg(), client);
        await router.ChatAsync(Msg, null, false, RoutingMode.Prefer, preferredModel: "ghost");
        Assert.Equal(("main", "light"), client.Calls[^1]);
    }

    [Fact]
    public async Task 優先_ピン時は通常移行もそのサーバ内に限定する()
    {
        var client = new CapturingClient();
        var router = new LlmRouter(Reg(), client);
        await router.ChatAsync(Msg, null, false, RoutingMode.Prefer,
            preferredModel: "ghost", preferredProvider: "edge");
        Assert.Equal(("edge", "light"), Assert.Single(client.Calls));
    }

    [Fact]
    public async Task 強制_全サーバで選好不可なら明示エラー_通常へ移行しない()
    {
        var client = new CapturingClient();
        var router = new LlmRouter(Reg(), client);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => router.ChatAsync(Msg, null, false, RoutingMode.Force, preferredModel: "ghost"));
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task 通常_ホット最良が選好より上Rankならホットを使う()
    {
        var client = new CapturingClient();
        var probe = new FakeProbe(new() { ["main"] = ["heavy"] });
        var router = new LlmRouter(Reg(), client, probe: probe);
        await router.ChatAsync(Msg, null, false, RoutingMode.Normal);
        Assert.Equal(("main", "heavy"), client.Calls[^1]);
    }

    [Fact]
    public async Task 通常_ホット無しなら最下位を使う()
    {
        var client = new CapturingClient();
        var router = new LlmRouter(Reg(), client, probe: new FakeProbe(new()));
        await router.ChatAsync(Msg, null, false, RoutingMode.Normal);
        Assert.Equal(("main", "light"), client.Calls[^1]);
    }
}
