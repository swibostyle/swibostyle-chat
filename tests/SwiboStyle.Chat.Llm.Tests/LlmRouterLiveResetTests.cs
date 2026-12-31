using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmRouterLiveResetTests
{
    private static readonly IReadOnlyList<LlmChatMessage> Msg = [new("user", "hi")];

    private sealed class PartialThenFail(bool streamBeforeFailure) : ILlmStreamingClient
    {
        public List<string> Calls { get; } = [];

        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default) =>
            ChatStreamAsync(provider, model, messages, tools, keepAlive, null, null, ct);

        public Task<LlmChatResult> ChatStreamAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools, string? keepAlive, string? reasoningEffort, Action<LlmDelta>? onDelta, CancellationToken ct)
        {
            Calls.Add(provider.Name);
            if (provider.Name == "一番手")
            {
                if (streamBeforeFailure)
                    onDelta?.Invoke(LlmDelta.Content("途中まで"));
                throw new HttpRequestException("接続が切れました");
            }
            onDelta?.Invoke(LlmDelta.Content("二番手の答え"));
            return Task.FromResult(new LlmChatResult("二番手の答え", [], "stop"));
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }

    private static LlmRouter Router(ILlmClient client)
    {
        var registry = new LlmProviderRegistry();
        registry.ReplaceAll([
            new LlmProviderConfig(1, "一番手", LlmProviderKind.OpenAiCompatible, "http://a/v1", null, 100, [new LlmModelInfo("m", false)]),
            new LlmProviderConfig(2, "二番手", LlmProviderKind.OpenAiCompatible, "http://b/v1", null, 1, [new LlmModelInfo("m", false)]),
        ]);
        return new LlmRouter(registry, client);
    }

    [Fact]
    public async Task 印の無い例外でも途中まで流した出力は次の候補の前に巻き戻す()
    {
        var client = new PartialThenFail(streamBeforeFailure: true);
        var deltas = new List<LlmDelta>();

        var turn = await Router(client).ChatAsync(Msg, onDelta: deltas.Add);

        Assert.Equal("二番手", turn.ProviderName);
        Assert.Equal([LlmDelta.Content("途中まで"), LlmDelta.Reset, LlmDelta.Content("二番手の答え")], deltas);
    }

    [Fact]
    public async Task 何も流していない失敗では巻き戻しを出さない()
    {
        var client = new PartialThenFail(streamBeforeFailure: false);
        var deltas = new List<LlmDelta>();

        var turn = await Router(client).ChatAsync(Msg, onDelta: deltas.Add);

        Assert.Equal("二番手", turn.ProviderName);
        Assert.Equal([LlmDelta.Content("二番手の答え")], deltas);
    }
}
