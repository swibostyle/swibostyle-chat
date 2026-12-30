using System.Net;
using System.Text;
using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class RoutingLlmClientReductionTests
{
    private static readonly LlmToolSpec LongTool = new(
        "get_stock",
        "指定した棚・項目の最新の在庫数を取得する。貸出・返却・予約などに対応し、鮮度（観測時刻）も併せて返す。",
        new { type = "object" });

    private static readonly LlmProviderConfig LocalProvider =
        new(1, "local", LlmProviderKind.Local, "inproc://local", null, -1_000_000, [new LlmModelInfo("qwen", false)]);

    private static readonly LlmProviderConfig HttpProvider =
        new(2, "http", LlmProviderKind.OpenAiCompatible, "http://x/v1", null, 0, [new LlmModelInfo("m", false)]);

    private sealed class CapturingLocalClient : ILocalLlmClient
    {
        public IReadOnlyList<LlmChatMessage>? ReceivedMessages { get; private set; }
        public IReadOnlyList<LlmToolSpec>? ReceivedTools { get; private set; }

        public Task<LlmChatResult> ChatAsync(
            LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        {
            ReceivedMessages = messages;
            ReceivedTools = tools;
            return Task.FromResult(new LlmChatResult("ok", [], "stop"));
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);

        public Task WarmUpAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private sealed class CapturingSseHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "data: {\"choices\":[{\"delta\":{\"content\":\"はい\"},\"finish_reason\":\"stop\"}]}\n",
                    Encoding.UTF8, "text/event-stream"),
            };
        }
    }

    private static List<LlmChatMessage> Messages() =>
    [
        new("system", "あなたは図書館の案内係の「太郎」です。担当館は「中央館」。\n\n# あなたの立場\n- 職種：司書"),
        new("user", "調子はどう？"),
    ];

    [Fact]
    public async Task tool_choiceはHTTP分岐で送られLocal分岐では縮約つきの通常呼び出しへ落ちる()
    {
        var handler = new CapturingSseHandler();
        var local = new CapturingLocalClient();
        IToolChoiceClient client = new RoutingLlmClient(new OpenAiCompatibleClient(new StubFactory(handler)), local);
        var tools = new List<LlmToolSpec> { LongTool };

        var http = await client.ChatStreamAsync(HttpProvider, "m", Messages(), tools, null, null, null, LlmToolChoice.Required(1024), default);
        Assert.Contains("\"tool_choice\":\"required\"", handler.Body);
        Assert.Contains("\"max_tokens\":1024", handler.Body);
        Assert.True(http.ToolChoiceApplied);

        var viaLocal = await client.ChatStreamAsync(LocalProvider, "qwen", Messages(), tools, null, null, null, LlmToolChoice.Required(1024), default);
        Assert.False(viaLocal.ToolChoiceApplied);
        Assert.NotNull(local.ReceivedTools);
        Assert.NotEqual(LongTool.Description, local.ReceivedTools![0].Description);
    }

    [Fact]
    public async Task Local分岐_ChatAsyncはReduceを通ってから渡される()
    {
        var local = new CapturingLocalClient();
        var client = new RoutingLlmClient(new OpenAiCompatibleClient(new StubFactory(new CapturingSseHandler())), local);

        await client.ChatAsync(LocalProvider, "qwen", Messages(), [LongTool]);

        Assert.NotNull(local.ReceivedMessages);
        Assert.DoesNotContain(local.ReceivedMessages!, m => m.Content is { } c && c.Contains("# あなたの立場"));
        Assert.Contains(local.ReceivedMessages!, m => m.Content is { } c && c.Contains("最終応答は1メッセージだけ"));
        var tool = Assert.Single(local.ReceivedTools!);
        Assert.True(tool.Description.Length < LongTool.Description.Length);
    }

    [Fact]
    public async Task Local分岐_ChatStreamAsyncもReduceを通る()
    {
        var local = new CapturingLocalClient();
        var client = new RoutingLlmClient(new OpenAiCompatibleClient(new StubFactory(new CapturingSseHandler())), local);

        await client.ChatStreamAsync(LocalProvider, "qwen", Messages(), [LongTool], null, null, null, CancellationToken.None);

        var tool = Assert.Single(local.ReceivedTools!);
        Assert.True(tool.Description.Length < LongTool.Description.Length);
    }

    [Fact]
    public async Task Local分岐_ChatWithJsonSchemaAsyncもReduceを通る()
    {
        var local = new CapturingLocalClient();
        var client = new RoutingLlmClient(new OpenAiCompatibleClient(new StubFactory(new CapturingSseHandler())), local);

        await client.ChatWithJsonSchemaAsync(LocalProvider, "qwen", Messages(), new { type = "object" });

        Assert.NotNull(local.ReceivedMessages);
        Assert.Contains(local.ReceivedMessages!, m => m.Content is { } c && c.Contains("最終応答は1メッセージだけ"));
    }

    [Fact]
    public async Task 非Local分岐_HTTP経路はReduceされずフル内容がそのまま送信される()
    {
        var handler = new CapturingSseHandler();
        var client = new RoutingLlmClient(new OpenAiCompatibleClient(new StubFactory(handler)), new CapturingLocalClient());

        await client.ChatAsync(HttpProvider, "m", Messages(), [LongTool]);

        Assert.NotNull(handler.Body);
        using var doc = System.Text.Json.JsonDocument.Parse(handler.Body!);
        var systemContent = doc.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
        var toolDescription = doc.RootElement.GetProperty("tools")[0].GetProperty("function").GetProperty("description").GetString();

        Assert.Contains("# あなたの立場", systemContent);
        Assert.Equal(LongTool.Description, toolDescription);
    }

    [Fact]
    public async Task 非Local分岐_ChatStreamAsyncもReduceされずフル内容がそのまま送信される()
    {
        var handler = new CapturingSseHandler();
        var client = new RoutingLlmClient(new OpenAiCompatibleClient(new StubFactory(handler)), new CapturingLocalClient());

        await client.ChatStreamAsync(HttpProvider, "m", Messages(), [LongTool], null, null, null, CancellationToken.None);

        Assert.NotNull(handler.Body);
        using var doc = System.Text.Json.JsonDocument.Parse(handler.Body!);
        var systemContent = doc.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
        var toolDescription = doc.RootElement.GetProperty("tools")[0].GetProperty("function").GetProperty("description").GetString();

        Assert.Contains("# あなたの立場", systemContent);
        Assert.Equal(LongTool.Description, toolDescription);
    }

    [Fact]
    public async Task 非Local分岐_ChatWithJsonSchemaAsyncもReduceされずフル内容がそのまま送信される()
    {
        var handler = new CapturingSseHandler();
        var client = new RoutingLlmClient(new OpenAiCompatibleClient(new StubFactory(handler)), new CapturingLocalClient());

        await client.ChatWithJsonSchemaAsync(HttpProvider, "m", Messages(), new { type = "object" });

        Assert.NotNull(handler.Body);
        using var doc = System.Text.Json.JsonDocument.Parse(handler.Body!);
        var systemContent = doc.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();

        Assert.Contains("# あなたの立場", systemContent);
    }

    [Fact]
    public async Task Local未登録なら例外になる()
    {
        var client = new RoutingLlmClient(new OpenAiCompatibleClient(new StubFactory(new CapturingSseHandler())));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.ChatAsync(LocalProvider, "qwen", Messages()));
    }
}
