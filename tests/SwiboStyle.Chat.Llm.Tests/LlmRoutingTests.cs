using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmRoutingTests
{
    private static LlmProviderConfig Provider(int id, string name, int priority, params LlmModelInfo[] models) =>
        new(id, name, LlmProviderKind.Ollama, $"http://h{id}/v1", null, priority, models);

    [Fact]
    public void レジストリは優先度降順_プライマリとフォールバックを返す()
    {
        var reg = new LlmProviderRegistry();
        reg.ReplaceAll([
            Provider(1, "low", 0, new LlmModelInfo("m", false)),
            Provider(2, "high", 10, new LlmModelInfo("m", false)),
            Provider(3, "mid", 5, new LlmModelInfo("m", false)),
        ]);

        Assert.Equal(["high", "mid", "low"], reg.Ordered.Select(p => p.Name));
        Assert.Equal("high", reg.Primary!.Name);
        Assert.Equal("low", reg.Fallback!.Name);
    }

    [Fact]
    public void プロバイダが1つならプライマリとフォールバックは同一()
    {
        var reg = new LlmProviderRegistry();
        reg.ReplaceAll([Provider(1, "only", 0, new LlmModelInfo("m", false))]);
        Assert.Equal(reg.Primary!.Name, reg.Fallback!.Name);
        Assert.Single(reg.Ordered);
    }

    [Fact]
    public void モデル選択_RankとVision要件でモデルを引く()
    {
        var p = Provider(1, "p", 0, new LlmModelInfo("text", false, 0), new LlmModelInfo("vis", true, 1));

        Assert.Equal("vis", p.BestModel(requireVision: false)!.Name);
        Assert.Equal("text", p.LeastModel(requireVision: false)!.Name);
        Assert.Equal("vis", p.BestModel(requireVision: true)!.Name);
        Assert.Equal("vis", p.FindModel("vis", requireVision: false)!.Name);
        Assert.Equal("vis", p.BestHot(new HashSet<string> { "vis" }, requireVision: false)!.Name);
        Assert.Null(Provider(2, "q", 0, new LlmModelInfo("text", false)).BestModel(requireVision: true));
    }

    [Fact]
    public void フォールバックenv_登録が空ならエンドポイントから合成する()
    {
        var configs = new List<LlmProviderConfig>();
        LlmFallbackOverride.Apply(configs, "http://nas:11434/v1", "qwen3:0.6b", null);

        var fb = Assert.Single(configs);
        Assert.Equal("http://nas:11434/v1", fb.BaseUrl);
        Assert.Equal("qwen3:0.6b", Assert.Single(fb.Models).Name);
    }

    [Fact]
    public void フォールバックenv_最小優先度のエンドポイントとモデルを上書きする()
    {
        var configs = new List<LlmProviderConfig>
        {
            Provider(1, "fallback", 0, new LlmModelInfo("old", false)),
            Provider(2, "primary", 10, new LlmModelInfo("big", false)),
        };
        LlmFallbackOverride.Apply(configs, "http://override/v1", "newmodel", "newvision");

        var fb = configs.First(c => c.Name == "fallback");
        Assert.Equal("http://override/v1", fb.BaseUrl);
        Assert.Contains(fb.Models, m => m is { Name: "newmodel", SupportsVision: false });
        Assert.Contains(fb.Models, m => m is { Name: "newvision", SupportsVision: true });

        var primary = configs.First(c => c.Name == "primary");
        Assert.Equal("http://h2/v1", primary.BaseUrl);
        Assert.Equal("big", Assert.Single(primary.Models).Name);
    }

    [Fact]
    public void フォールバックenv_何も設定されていなければ変更しない()
    {
        var configs = new List<LlmProviderConfig> { Provider(1, "p", 0, new LlmModelInfo("m", false)) };
        LlmFallbackOverride.Apply(configs, null, null, null);
        Assert.Equal("http://h1/v1", configs[0].BaseUrl);
    }

    [Fact]
    public async Task ルータ_プライマリ失敗時にフォールバックへ落ちる()
    {
        var reg = new LlmProviderRegistry();
        reg.ReplaceAll([
            Provider(1, "fallback", 0, new LlmModelInfo("small", false)),
            Provider(2, "primary", 10, new LlmModelInfo("big", false)),
        ]);
        var client = new FakeClient(failOn: "big");
        var router = new LlmRouter(reg, client);

        var result = await router.CompleteAsync([new LlmChatMessage("user", "hi")]);
        Assert.Equal("fallback", result.ProviderName);
        Assert.Equal("small", result.Model);
        Assert.Equal(["big", "small"], client.Attempts);
    }

    [Fact]
    public async Task ルータ_候補が無ければ例外()
    {
        var reg = new LlmProviderRegistry();
        reg.ReplaceAll([Provider(1, "p", 0, new LlmModelInfo("text", false))]);
        var router = new LlmRouter(reg, new FakeClient());
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => router.CompleteAsync([new LlmChatMessage("user", "x")], requireVision: true));
    }

    [Fact]
    public async Task ルータ_tool_choiceは対応クライアントにだけ載せ非対応は通常呼び出しへ落ちる()
    {
        var reg = new LlmProviderRegistry();
        reg.ReplaceAll([Provider(1, "p", 0, new LlmModelInfo("text", false))]);
        var capable = new ToolChoiceFakeClient();
        var withChoice = await new LlmRouter(reg, capable).ChatAsync([new LlmChatMessage("user", "hi")],
            tools: [new LlmToolSpec("noop", "終端", new { type = "object" })], toolChoice: LlmToolChoice.Required(1024));
        Assert.Equal("required", capable.Received?.Mode);
        Assert.Equal(1024, capable.Received?.MaxTokens);
        Assert.True(withChoice.Result.ToolChoiceApplied);
        await new LlmRouter(reg, capable).ChatAsync([new LlmChatMessage("user", "hi")]);
        Assert.Equal(1, capable.ToolChoiceCalls);

        var plain = new FakeClient();
        var fallback = await new LlmRouter(reg, plain).ChatAsync([new LlmChatMessage("user", "hi")],
            tools: [new LlmToolSpec("noop", "終端", new { type = "object" })], toolChoice: LlmToolChoice.Required(1024));
        Assert.False(fallback.Result.ToolChoiceApplied);
        Assert.Equal(["text"], plain.Attempts);
    }

    private sealed class ToolChoiceFakeClient : ILlmClient, IToolChoiceClient
    {
        public LlmToolChoice? Received;
        public int ToolChoiceCalls;

        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages, IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
            => Task.FromResult(new LlmChatResult("ok", [], "stop"));

        public Task<LlmChatResult> ChatStreamAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools, string? keepAlive, string? reasoningEffort, Action<LlmDelta>? onDelta, LlmToolChoice toolChoice, CancellationToken ct)
        {
            Received = toolChoice;
            ToolChoiceCalls++;
            return Task.FromResult(new LlmChatResult(null, [new LlmToolCall("1", "noop", "{}")], "tool_calls", ToolChoiceApplied: true));
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class FakeClient(string? failOn = null) : ILlmClient
    {
        public List<string> Attempts { get; } = [];

        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages, IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        {
            Attempts.Add(model);
            if (model == failOn)
                throw new LlmRequestException("boom");
            return Task.FromResult(new LlmChatResult($"ok:{model}", [], "stop"));
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }
}
