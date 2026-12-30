using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmBudgetAndRoutingTests
{
    private sealed class CapturingClient : ILlmClient
    {
        public List<(string Provider, string Model)> Calls { get; } = [];
        public bool FailNext { get; set; }
        public bool ThrowCancelled { get; set; }
        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        {
            Calls.Add((provider.Name, model));
            if (FailNext)
            {
                FailNext = false;
                if (ThrowCancelled)
                    throw new OperationCanceledException("cancelled");
                throw new InvalidOperationException("boom");
            }
            return Task.FromResult(new LlmChatResult("ok", [], "stop"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class DenyBudget(params int[] deniedProviderIds) : ILlmBudget
    {
        public List<int> Recorded { get; } = [];
        public List<int> Released { get; } = [];
        public Task<LlmBudgetDecision> TryReserveAsync(int providerId, CancellationToken ct = default)
        {
            if (deniedProviderIds.Contains(providerId))
                return Task.FromResult(LlmBudgetDecision.Deny("上限"));
            Recorded.Add(providerId);
            return Task.FromResult(LlmBudgetDecision.Ok);
        }
        public Task ReleaseAsync(int providerId, int? reservedDay, CancellationToken ct = default)
        {
            Released.Add(providerId);
            return Task.CompletedTask;
        }
    }

    private static readonly IReadOnlyList<LlmChatMessage> Msg = [new("user", "hi")];

    private static LlmProviderRegistry Registry()
    {
        var r = new LlmProviderRegistry();
        r.ReplaceAll(
        [
            new LlmProviderConfig(1, "local", LlmProviderKind.Ollama, "http://x/v1", null, 10, [new LlmModelInfo("qwen3:0.6b", false)]),
            new LlmProviderConfig(2, "expert", LlmProviderKind.OpenAi, "https://api/v1", "k", 100, [new LlmModelInfo("gpt-x", false)],
                ExcludeFromDefaultRouting: true, DailyCallBudget: 5),
        ]);
        return r;
    }

    [Fact]
    public void DefaultChainは除外プロバイダを含まない_Orderedは含む()
    {
        var r = Registry();
        Assert.DoesNotContain(r.DefaultChain, p => p.Name == "expert");
        Assert.Contains(r.DefaultChain, p => p.Name == "local");
        Assert.Contains(r.Ordered, p => p.Name == "expert");
    }

    [Fact]
    public async Task 既定経路は除外プロバイダへ落ちない_選好なら使える()
    {
        var client = new CapturingClient();
        var router = new LlmRouter(Registry(), client);

        await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal);
        Assert.Equal(("local", "qwen3:0.6b"), client.Calls[^1]);

        await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal,
            preferredModel: "gpt-x", preferredProvider: "expert");
        Assert.Equal(("expert", "gpt-x"), client.Calls[^1]);
    }

    [Fact]
    public async Task バジェット上限の専門家はフォールバックせず明示エラー()
    {
        var client = new CapturingClient();
        var router = new LlmRouter(Registry(), client, new DenyBudget(2));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Force,
                preferredModel: "gpt-x", preferredProvider: "expert"));
        Assert.Empty(client.Calls);
        Assert.Contains("上限", ex.InnerException?.Message ?? ex.Message);
    }

    [Fact]
    public async Task 成功した呼び出しだけ記録する()
    {
        var client = new CapturingClient();
        var budget = new DenyBudget();
        var router = new LlmRouter(Registry(), client, budget);

        await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal);
        Assert.Equal([1], budget.Recorded);
    }

    [Fact]
    public async Task 失敗した呼び出しは予約を解放し次の候補へ落ちる()
    {
        var r = new LlmProviderRegistry();
        r.ReplaceAll(
        [
            new LlmProviderConfig(1, "primary", LlmProviderKind.Ollama, "http://x/v1", null, 100, [new LlmModelInfo("m1", false)]),
            new LlmProviderConfig(2, "fallback", LlmProviderKind.Ollama, "http://y/v1", null, 10, [new LlmModelInfo("m2", false)]),
        ]);
        var client = new CapturingClient { FailNext = true };
        var budget = new DenyBudget();
        var router = new LlmRouter(r, client, budget);

        await router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal);

        Assert.Equal([1, 2], budget.Recorded);
        Assert.Equal([1], budget.Released);
    }

    [Fact]
    public async Task キャンセル起因の失敗でも予約を解放する()
    {
        var client = new CapturingClient { FailNext = true, ThrowCancelled = true };
        var budget = new DenyBudget();
        var router = new LlmRouter(Registry(), client, budget);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => router.ChatAsync(Msg, null, requireVision: false, RoutingMode.Normal));

        Assert.Equal([1], budget.Recorded);
        Assert.Equal([1], budget.Released);
    }
}
