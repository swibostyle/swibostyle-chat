using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmRouterJsonSchemaTests
{
    private static LlmProviderConfig Provider(int id, string name, int priority) =>
        new(id, name, LlmProviderKind.Ollama, $"http://h{id}/v1", null, priority, [new LlmModelInfo("m", false)]);

    private sealed class SchemaCapableClient : ILlmClient, IJsonSchemaClient
    {
        public object? LastSchema { get; private set; }
        public string? LastReasoningEffort { get; private set; }
        public bool PlainCalled { get; private set; }

        public Task<LlmChatResult> ChatWithJsonSchemaAsync(
            LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            object jsonSchema, string? keepAlive = null, string? reasoningEffort = null, CancellationToken ct = default)
        {
            LastSchema = jsonSchema;
            LastReasoningEffort = reasoningEffort;
            return Task.FromResult(new LlmChatResult("{\"ok\":true}", [], "stop"));
        }

        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages, IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        {
            PlainCalled = true;
            return Task.FromResult(new LlmChatResult("plain", [], "stop"));
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class PlainClient : ILlmClient
    {
        public bool PlainCalled { get; private set; }

        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages, IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        {
            PlainCalled = true;
            return Task.FromResult(new LlmChatResult("plain", [], "stop"));
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    [Fact]
    public async Task jsonSchema指定時はIJsonSchemaClientへ振る()
    {
        var reg = new LlmProviderRegistry();
        reg.ReplaceAll([Provider(1, "p", 0)]);
        var client = new SchemaCapableClient();
        var router = new LlmRouter(reg, client);
        object schema = new { type = "object" };

        var turn = await router.ChatAsync([new LlmChatMessage("user", "hi")], jsonSchema: schema);

        Assert.Same(schema, client.LastSchema);
        Assert.False(client.PlainCalled);
        Assert.Equal("{\"ok\":true}", turn.Result.Content);
    }

    [Fact]
    public async Task jsonSchema指定時もreasoningEffortをIJsonSchemaClientへ渡す()
    {
        var reg = new LlmProviderRegistry();
        reg.ReplaceAll([Provider(1, "p", 0)]);
        var client = new SchemaCapableClient();
        var router = new LlmRouter(reg, client);

        await router.ChatAsync([new LlmChatMessage("user", "hi")], jsonSchema: new { type = "object" }, reasoningEffort: "none");

        Assert.Equal("none", client.LastReasoningEffort);
    }

    [Fact]
    public async Task 非対応クライアントへはスキーマ無しでフォールバックする()
    {
        var reg = new LlmProviderRegistry();
        reg.ReplaceAll([Provider(1, "p", 0)]);
        var client = new PlainClient();
        var router = new LlmRouter(reg, client);

        var turn = await router.ChatAsync([new LlmChatMessage("user", "hi")], jsonSchema: new { type = "object" });

        Assert.True(client.PlainCalled);
        Assert.Equal("plain", turn.Result.Content);
    }
}
