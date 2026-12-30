using SwiboStyle.Chat.Llm;
using SwiboStyle.Chat.Llm.Runner;

namespace SwiboStyle.Chat.Llm.Tests;

public class RoutingLlmClientRunnerTests
{
    private static readonly LlmProviderConfig RunnerProvider =
        new(1, "runner1", LlmProviderKind.Runner, "", null, 0, [new LlmModelInfo("m", false)]);

    private sealed class StubFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new NeverCalledHandler());
    }

    private sealed class NeverCalledHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => throw new InvalidOperationException("HTTP 経路は呼ばれないはずです。");
    }

    private sealed class FakeRunnerLlmClient : IRunnerLlmClient
    {
        public LlmProviderConfig? ReceivedProvider { get; private set; }
        public string? ReceivedModel { get; private set; }
        public IReadOnlyList<LlmChatMessage>? ReceivedMessages { get; private set; }
        public IReadOnlyList<LlmToolSpec>? ReceivedTools { get; private set; }
        public string? ReceivedKeepAlive { get; private set; }
        public string? ReceivedReasoningEffort { get; private set; }
        public Action<LlmDelta>? ReceivedOnContentDelta { get; private set; }
        public LlmToolChoice? ReceivedToolChoice { get; private set; }
        public object? ReceivedJsonSchema { get; private set; }
        public bool JsonSchemaCalled { get; private set; }
        public int? ContextTokensToReturn { get; set; }

        public Task<LlmChatResult> ChatWithJsonSchemaAsync(
            LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            object jsonSchema, string? keepAlive = null, string? reasoningEffort = null, CancellationToken ct = default)
        {
            JsonSchemaCalled = true;
            ReceivedJsonSchema = jsonSchema;
            return ChatStreamAsync(provider, model, messages, tools: null, keepAlive, reasoningEffort, onDelta: null, ct);
        }

        public Task<LlmChatResult> ChatStreamAsync(
            LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools, string? keepAlive, string? reasoningEffort, Action<LlmDelta>? onDelta,
            LlmToolChoice toolChoice, CancellationToken ct)
        {
            ReceivedToolChoice = toolChoice;
            return ChatStreamAsync(provider, model, messages, tools, keepAlive, reasoningEffort, onDelta, ct)
                .ContinueWith(t => t.Result with { ToolChoiceApplied = true }, ct);
        }

        public Task<LlmChatResult> ChatAsync(
            LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
            => ChatStreamAsync(provider, model, messages, tools, keepAlive, reasoningEffort: null, onDelta: null, ct);

        public Task<LlmChatResult> ChatStreamAsync(
            LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools, string? keepAlive, string? reasoningEffort, Action<LlmDelta>? onDelta, CancellationToken ct)
        {
            ReceivedProvider = provider;
            ReceivedModel = model;
            ReceivedMessages = messages;
            ReceivedTools = tools;
            ReceivedKeepAlive = keepAlive;
            ReceivedReasoningEffort = reasoningEffort;
            ReceivedOnContentDelta = onDelta;
            return Task.FromResult(new LlmChatResult("ok", [], "stop"));
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(["m"]);

        public Task<int?> GetModelContextTokensAsync(LlmProviderConfig provider, string model, CancellationToken ct = default)
            => Task.FromResult(ContextTokensToReturn);
    }

    private static List<LlmChatMessage> Messages() => [new("user", "こんにちは")];

    [Fact]
    public async Task Runner分岐_ChatStreamAsyncはフェイクへ引数がそのまま届く()
    {
        var runner = new FakeRunnerLlmClient();
        var client = new RoutingLlmClient(new OpenAiCompatibleClient(new StubFactory()), local: null, runner: runner);
        var tools = new List<LlmToolSpec> { new("t", "desc", new { type = "object" }) };
        Action<LlmDelta> onDelta = _ => { };

        var result = await client.ChatStreamAsync(RunnerProvider, "m", Messages(), tools, "30m", "none", onDelta, CancellationToken.None);

        Assert.Equal("ok", result.Content);
        Assert.Same(RunnerProvider, runner.ReceivedProvider);
        Assert.Equal("m", runner.ReceivedModel);
        Assert.Same(tools, runner.ReceivedTools);
        Assert.Equal("30m", runner.ReceivedKeepAlive);
        Assert.Equal("none", runner.ReceivedReasoningEffort);
        Assert.Same(onDelta, runner.ReceivedOnContentDelta);
    }

    [Fact]
    public async Task Runner分岐_tool_choiceはフェイクへ届きAppliedで返る()
    {
        var runner = new FakeRunnerLlmClient();
        var client = new RoutingLlmClient(new OpenAiCompatibleClient(new StubFactory()), local: null, runner: runner);
        var tools = new List<LlmToolSpec> { new("noop", "終端", new { type = "object" }) };

        var result = await ((IToolChoiceClient)client).ChatStreamAsync(RunnerProvider, "m", Messages(), tools, null, null, null,
            LlmToolChoice.Required(2048), CancellationToken.None);

        Assert.Equal("required", runner.ReceivedToolChoice?.Mode);
        Assert.Equal(2048, runner.ReceivedToolChoice?.MaxTokens);
        Assert.True(result.ToolChoiceApplied);
        Assert.Same(tools, runner.ReceivedTools);
    }

    [Fact]
    public async Task Runner未登録のChatAsyncはInvalidOperationException()
    {
        var client = new RoutingLlmClient(new OpenAiCompatibleClient(new StubFactory()));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.ChatAsync(RunnerProvider, "m", Messages()));
    }

    [Fact]
    public async Task GetModelContextTokensAsync_Runnerのときフェイクの値を返す()
    {
        var runner = new FakeRunnerLlmClient { ContextTokensToReturn = 8192 };
        var client = new RoutingLlmClient(new OpenAiCompatibleClient(new StubFactory()), local: null, runner: runner);

        var tokens = await client.GetModelContextTokensAsync(RunnerProvider, "m");

        Assert.Equal(8192, tokens);
    }

    [Fact]
    public async Task GetModelContextTokensAsync_Runner未登録ならnull()
    {
        var client = new RoutingLlmClient(new OpenAiCompatibleClient(new StubFactory()));

        var tokens = await client.GetModelContextTokensAsync(RunnerProvider, "m");

        Assert.Null(tokens);
    }
    [Fact]
    public async Task 構造化出力のスキーマはRunnerへ渡る()
    {
        var runner = new FakeRunnerLlmClient();
        var routing = new RoutingLlmClient(new OpenAiCompatibleClient(new StubFactory()), local: null, runner: runner);
        var schema = new { type = "object" };

        await routing.ChatWithJsonSchemaAsync(RunnerProvider, "m", [new LlmChatMessage("user", "hi")], schema);

        Assert.True(runner.JsonSchemaCalled);
        Assert.Same(schema, runner.ReceivedJsonSchema);
        Assert.Null(runner.ReceivedTools);
        Assert.Null(runner.ReceivedOnContentDelta);
    }
}
