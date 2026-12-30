using System.Net;
using System.Text;
using System.Text.Json;
using SwiboStyle.Chat.Llm;
using SwiboStyle.Chat.Llm.Runner;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlamaServerClientTests
{
    private static readonly Uri BaseUrl = new("http://x/");

    private sealed class CapturingSseHandler(string sse) : HttpMessageHandler
    {
        public string? Body { get; private set; }
        public Uri? Uri { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Uri = request.RequestUri;
            if (request.Content is not null)
                Body = await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sse, Encoding.UTF8, "text/event-stream"),
            };
        }
    }

    private sealed class JsonHandler(string? body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? RequestBody { get; private set; }
        public Uri? Uri { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Uri = request.RequestUri;
            if (request.Content is not null)
                RequestBody = await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status)
            {
                Content = body is null ? null : new StringContent(body, Encoding.UTF8, "application/json"),
            };
        }
    }

    private static LlamaServerClient Client(HttpMessageHandler handler) => new(new HttpClient(handler), BaseUrl);

    private static LlamaServerClient Client(HttpMessageHandler handler, LlmClientOptions options) =>
        new(new HttpClient(handler), BaseUrl, options);

    [Fact]
    public void RunnerContract_version_is_6()
    {
        Assert.Equal(7, RunnerContract.Version);
    }

    private const string DoneSse =
        "data: {\"choices\":[{\"delta\":{\"content\":\"はい\"},\"finish_reason\":\"stop\"}]}\n" + "data: [DONE]\n";

    [Fact]
    public async Task 拡張は解釈されずそのままbodyへ載る()
    {
        var handler = new CapturingSseHandler(DoneSse);
        var extras = new Dictionary<string, JsonElement>
        {
            [RunnerExtras.ResponseFormat] = JsonSerializer.SerializeToElement(new { type = "json_schema" }),
            ["top_k"] = JsonSerializer.SerializeToElement(40),
        };

        var result = await Client(handler).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 1,
            onDelta: null, ct: default, extras: extras);

        Assert.Contains("\"response_format\":{\"type\":\"json_schema\"}", handler.Body);
        Assert.Contains("\"top_k\":40", handler.Body);
        Assert.Equal([RunnerExtras.ResponseFormat, "top_k"], result.ExtrasApplied);
        Assert.Empty(result.ExtrasRefused!);
    }

    [Fact]
    public async Task 自分が書く鍵とディスク名と空キーは載せずに名乗る()
    {
        var handler = new CapturingSseHandler(DoneSse);
        var extras = new Dictionary<string, JsonElement>
        {
            ["id_slot"] = JsonSerializer.SerializeToElement(99),
            ["messages"] = JsonSerializer.SerializeToElement("のっとり"),
            ["slot_save_path"] = JsonSerializer.SerializeToElement("/tmp/x"),
            ["  "] = JsonSerializer.SerializeToElement(1),
            ["top_p"] = JsonSerializer.SerializeToElement(0.9),
        };

        var result = await Client(handler).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 7,
            onDelta: null, ct: default, extras: extras);

        Assert.Contains("\"id_slot\":7", handler.Body);
        Assert.DoesNotContain("\"id_slot\":99", handler.Body);
        Assert.DoesNotContain("のっとり", handler.Body);
        Assert.DoesNotContain("slot_save_path", handler.Body);
        Assert.Contains("\"top_p\":0.9", handler.Body);

        Assert.Equal(["top_p"], result.ExtrasApplied);
        Assert.Equal(4, result.ExtrasRefused!.Count);
        Assert.Contains("id_slot", result.ExtrasRefused);
        Assert.Contains("slot_save_path", result.ExtrasRefused);
    }

    [Fact]
    public async Task 拡張を渡さない呼び出しはv4と同じbodyのまま()
    {
        var handler = new CapturingSseHandler(DoneSse);

        var result = await Client(handler).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 3,
            onDelta: null, ct: default);

        using var body = JsonDocument.Parse(handler.Body!);
        var keys = body.RootElement.EnumerateObject().Select(x => x.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(["cache_prompt", "id_slot", "messages", "model", "return_progress", "stream"], keys);
        Assert.Empty(result.ExtrasApplied!);
        Assert.Empty(result.ExtrasRefused!);
    }

    [Fact]
    public async Task ChatStreamAsync_sends_id_slot_cache_prompt_stream_and_tools()
    {
        const string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"はい\"},\"finish_reason\":\"stop\"}]}\n" + "data: [DONE]\n";
        var handler = new CapturingSseHandler(sse);
        var tools = new[] { new LlmToolSpec("read_stock", "在庫一覧", new { type = "object" }) };

        await Client(handler).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools, reasoningEffort: null, idSlot: 2, onDelta: null, ct: default);

        Assert.NotNull(handler.Body);
        Assert.Contains("\"id_slot\":2", handler.Body);
        Assert.Contains("\"cache_prompt\":true", handler.Body);
        Assert.Contains("\"return_progress\":true", handler.Body);
        Assert.Contains("\"stream\":true", handler.Body);
        Assert.Contains("\"tools\"", handler.Body);
        Assert.Contains("read_stock", handler.Body);
        Assert.Equal("/v1/chat/completions", handler.Uri!.AbsolutePath);
    }

    [Fact]
    public async Task ChatStreamAsync_fires_activity_heartbeat_on_choiceless_progress_chunks()
    {
        const string sse =
            "data: {\"prompt_progress\":{\"total\":1000,\"processed\":100}}\n" +
            "data: {\"prompt_progress\":{\"total\":1000,\"processed\":900}}\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"はい\"},\"finish_reason\":\"stop\"}]}\n" +
            "data: [DONE]\n";
        var handler = new CapturingSseHandler(sse);
        var activity = 0;

        var result = await Client(handler).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0,
            onDelta: null, ct: default, onActivity: () => activity++);

        Assert.Equal("はい", result.Content);
        Assert.True(activity >= 3, $"進捗2件＋contentチャンク1件で3回以上の心拍を期待したが {activity} 回だった");
    }

    [Fact]
    public async Task ChatStreamAsync_sends_max_tokens_when_specified()
    {
        const string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"は\"},\"finish_reason\":\"stop\"}]}\n" + "data: [DONE]\n";
        var handler = new CapturingSseHandler(sse);

        await Client(handler).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0,
            onDelta: null, ct: default, maxTokens: 1);

        Assert.NotNull(handler.Body);
        Assert.Contains("\"max_tokens\":1", handler.Body);
    }

    [Fact]
    public async Task ChatStreamAsync_sends_tool_choice_only_with_tools_and_reports_applied()
    {
        const string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"は\"},\"finish_reason\":\"stop\"}]}\n" + "data: [DONE]\n";
        var handler = new CapturingSseHandler(sse);
        var tools = new[] { new LlmToolSpec("noop", "終端", new { type = "object" }) };

        var result = await Client(handler).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools, reasoningEffort: null, idSlot: 0,
            onDelta: null, ct: default, maxTokens: 2048, toolChoice: "required");
        Assert.Contains("\"tool_choice\":\"required\"", handler.Body);
        Assert.Contains("\"max_tokens\":2048", handler.Body);
        Assert.True(result.ToolChoiceApplied);

        var without = new CapturingSseHandler(sse);
        var plain = await Client(without).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0,
            onDelta: null, ct: default, maxTokens: 2048, toolChoice: "required");
        Assert.DoesNotContain("tool_choice", without.Body);
        Assert.False(plain.ToolChoiceApplied);
    }

    [Fact]
    public async Task ChatStreamAsync_omits_max_tokens_when_not_specified()
    {
        const string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"は\"},\"finish_reason\":\"stop\"}]}\n" + "data: [DONE]\n";
        var handler = new CapturingSseHandler(sse);

        await Client(handler).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0,
            onDelta: null, ct: default);

        Assert.NotNull(handler.Body);
        Assert.DoesNotContain("max_tokens", handler.Body);
    }

    [Fact]
    public async Task ChatStreamAsync_sends_thinking_budget_tokens_when_specified()
    {
        const string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"は\"},\"finish_reason\":\"stop\"}]}\n" + "data: [DONE]\n";
        var handler = new CapturingSseHandler(sse);

        await Client(handler).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0,
            onDelta: null, ct: default, thinkingBudgetTokens: 2000);

        Assert.NotNull(handler.Body);
        Assert.Contains("\"thinking_budget_tokens\":2000", handler.Body);
    }

    [Fact]
    public async Task ChatStreamAsync_sends_thinking_budget_tokens_zero_when_specified()
    {
        const string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"は\"},\"finish_reason\":\"stop\"}]}\n" + "data: [DONE]\n";
        var handler = new CapturingSseHandler(sse);

        await Client(handler).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0,
            onDelta: null, ct: default, thinkingBudgetTokens: 0);

        Assert.NotNull(handler.Body);
        Assert.Contains("\"thinking_budget_tokens\":0", handler.Body);
    }

    [Fact]
    public async Task ChatStreamAsync_omits_thinking_budget_tokens_when_not_specified()
    {
        const string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"は\"},\"finish_reason\":\"stop\"}]}\n" + "data: [DONE]\n";
        var handler = new CapturingSseHandler(sse);

        await Client(handler).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0,
            onDelta: null, ct: default);

        Assert.NotNull(handler.Body);
        Assert.DoesNotContain("thinking_budget_tokens", handler.Body);
    }

    [Fact]
    public async Task ChatStreamAsync_maps_tool_result_message_and_assistant_tool_calls()
    {
        const string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"はい\"},\"finish_reason\":\"stop\"}]}\n" + "data: [DONE]\n";
        var handler = new CapturingSseHandler(sse);

        await Client(handler).ChatStreamAsync(
            "m",
            [
                new LlmChatMessage("user", "様子は？"),
                new LlmChatMessage("assistant", null, [new LlmToolCall("c1", "get_latest_image", "{}")]),
                new LlmChatMessage("tool", "入口の画像を添付", ToolCallId: "c1"),
            ],
            tools: null, reasoningEffort: null, idSlot: 0, onDelta: null, ct: default);

        Assert.NotNull(handler.Body);
        Assert.Contains("\"tool_call_id\":\"c1\"", handler.Body);
        Assert.Contains("\"tool_calls\"", handler.Body);
        Assert.Contains("get_latest_image", handler.Body);
    }

    [Fact]
    public async Task ChatStreamAsync_assembles_content_delta_and_reasoning_and_tool_calls()
    {
        const string sse =
            "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"考え中\"}}]}\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"こん\"}}]}\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"にちは\"}}]}\n" +
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"function\":{\"name\":\"open_valve\",\"arguments\":\"\"}}]}}]}\n" +
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"{\\\"sec\"}}]}}]}\n" +
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"onds\\\":5}\"}}]}}]}\n" +
            "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"tool_calls\"}]}\n" +
            "data: [DONE]\n";
        var deltas = new List<(LlmDeltaKind Kind, string Text)>();
        void Collect(LlmDelta d) => deltas.Add((d.Kind, d.Text));

        var result = await Client(new CapturingSseHandler(sse)).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0,
            onDelta: Collect, ct: default);

        Assert.Equal("こんにちは", result.Content);
        Assert.Equal("考え中", result.Reasoning);
        Assert.Equal([(LlmDeltaKind.Reasoning, "考え中"), (LlmDeltaKind.Content, "こん"), (LlmDeltaKind.Content, "にちは")],
            deltas.Where(d => d.Kind != LlmDeltaKind.ToolCall));
        Assert.Equal(3, deltas.Count(d => d.Kind == LlmDeltaKind.ToolCall));
        var call = Assert.Single(result.ToolCalls);
        Assert.Equal("open_valve", call.Name);
        Assert.Equal("call_1", call.Id);
        Assert.Equal("{\"seconds\":5}", call.ArgumentsJson);
        Assert.Equal("tool_calls", result.FinishReason);
    }

    [Fact]
    public async Task ChatStreamAsync_calls_onActivity_for_every_received_chunk()
    {
        const string sse =
            "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"考え中\"}}]}\n" +
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"function\":{\"name\":\"open_valve\",\"arguments\":\"{}\"}}]}}]}\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"はい\"},\"finish_reason\":\"stop\"}]}\n" +
            "data: [DONE]\n";
        var activityCount = 0;

        await Client(new CapturingSseHandler(sse)).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0,
            onDelta: null, ct: default, onActivity: () => activityCount++);

        Assert.Equal(3, activityCount);
    }

    [Fact]
    public async Task ChatStreamAsync_maps_timings_to_server_stats_and_prompt_tokens()
    {
        const string sse =
            "data: {\"choices\":[{\"delta\":{\"content\":\"はい\"},\"finish_reason\":\"stop\"}]}\n" +
            "data: {\"choices\":[],\"timings\":{\"prompt_n\":100,\"prompt_ms\":250.5,\"predicted_n\":20,\"predicted_ms\":80.0,\"cache_n\":50}}\n" +
            "data: [DONE]\n";

        var result = await Client(new CapturingSseHandler(sse)).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0, onDelta: null, ct: default);

        Assert.NotNull(result.ServerStats);
        Assert.Equal(100, result.ServerStats!.PromptEvalCount);
        Assert.Equal(250_500_000, result.ServerStats.PromptEvalDurationNs);
        Assert.Equal(20, result.ServerStats.EvalCount);
        Assert.Equal(80_000_000, result.ServerStats.EvalDurationNs);
        Assert.Equal(150, result.PromptTokens);
    }

    [Fact]
    public async Task ChatStreamAsync_prefers_usage_prompt_tokens_over_timings()
    {
        const string sse =
            "data: {\"choices\":[{\"delta\":{\"content\":\"はい\"},\"finish_reason\":\"stop\"}]}\n" +
            "data: {\"choices\":[],\"timings\":{\"prompt_n\":100,\"cache_n\":50},\"usage\":{\"prompt_tokens\":999}}\n" +
            "data: [DONE]\n";

        var result = await Client(new CapturingSseHandler(sse)).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0, onDelta: null, ct: default);

        Assert.Equal(999, result.PromptTokens);
    }

    [Fact]
    public async Task ChatStreamAsync_without_done_signal_throws()
    {
        const string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"途中\"}}]}\n";
        var ex = await Assert.ThrowsAsync<LlmRequestException>(() => Client(new CapturingSseHandler(sse)).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0, onDelta: null, ct: default));
        Assert.Contains("完了 signal", ex.Message);
    }

    [Fact]
    public async Task ChatStreamAsync_truncates_thinking_over_char_budget_and_returns_partial_result()
    {
        var sse = string.Concat(Enumerable.Range(0, 10)
            .Select(i => $"data: {{\"choices\":[{{\"delta\":{{\"reasoning_content\":\"考え直す その{i}。異なる言葉で。\"}}}}]}}\n"));
        var options = new LlmClientOptions { ThinkingCharBudget = 50 };

        var result = await Client(new CapturingSseHandler(sse), options).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0, onDelta: null, ct: default);

        Assert.True(result.ThinkingTruncated);
        Assert.Null(result.Content);
        Assert.NotNull(result.Reasoning);
    }

    [Fact]
    public async Task ChatStreamAsync_does_not_truncate_once_content_started()
    {
        var reasoningChunks = string.Concat(Enumerable.Range(0, 10)
            .Select(i => $"data: {{\"choices\":[{{\"delta\":{{\"reasoning_content\":\"補足説明 その{i} さらに続く言葉\"}}}}]}}\n"));
        const string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"はい\"}}]}\n";
        var full = sse + reasoningChunks + "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n" + "data: [DONE]\n";
        var options = new LlmClientOptions { ThinkingCharBudget = 50 };

        var result = await Client(new CapturingSseHandler(full), options).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0, onDelta: null, ct: default);

        Assert.False(result.ThinkingTruncated);
        Assert.Equal("はい", result.Content);
        Assert.Equal("stop", result.FinishReason);
    }

    [Fact]
    public async Task ChatStreamAsync_throws_degenerated_on_repeated_fragment()
    {
        var repeated = string.Concat(Enumerable.Repeat("ab", 150));
        var sse = $"data: {{\"choices\":[{{\"delta\":{{\"reasoning_content\":\"{repeated}\"}}}}]}}\n" + "data: [DONE]\n";

        var ex = await Assert.ThrowsAsync<LlmRequestException>(() => Client(new CapturingSseHandler(sse)).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0, onDelta: null, ct: default));

        Assert.Equal(LlmFailureKind.Degenerated, ex.Kind);
    }

    [Fact]
    public async Task SaveSlotAsync_posts_url_and_payload_and_parses_result()
    {
        var handler = new JsonHandler("{\"id_slot\":2,\"filename\":\"a.bin\",\"n_saved\":123,\"n_written\":456789,\"save_ms\":12.5}");

        var result = await Client(handler).SaveSlotAsync(2, "a.bin", default);

        Assert.Equal("/slots/2", handler.Uri!.AbsolutePath);
        Assert.Equal("action=save", handler.Uri.Query.TrimStart('?'));
        Assert.Contains("\"filename\":\"a.bin\"", handler.RequestBody);
        Assert.Equal(123, result.NSaved);
        Assert.Equal(456789, result.NWritten);
        Assert.Equal(12.5, result.SaveMs);
    }

    [Fact]
    public async Task SaveSlotAsync_tolerates_missing_fields()
    {
        var handler = new JsonHandler("{}");
        var result = await Client(handler).SaveSlotAsync(0, "a.bin", default);
        Assert.Null(result.NSaved);
        Assert.Null(result.NWritten);
        Assert.Null(result.SaveMs);
    }

    [Fact]
    public async Task RestoreSlotAsync_posts_url_and_payload_and_parses_n_restored()
    {
        var handler = new JsonHandler("{\"id_slot\":2,\"n_restored\":123,\"restore_ms\":9.1}");

        var result = await Client(handler).RestoreSlotAsync(2, "a.bin", default);

        Assert.Equal("/slots/2", handler.Uri!.AbsolutePath);
        Assert.Equal("action=restore", handler.Uri.Query.TrimStart('?'));
        Assert.Contains("\"filename\":\"a.bin\"", handler.RequestBody);
        Assert.Equal(123, result.NRestored);
        Assert.Equal(9.1, result.RestoreMs);
    }

    [Fact]
    public async Task RestoreSlotAsync_falls_back_to_n_read_when_n_restored_absent()
    {
        var handler = new JsonHandler("{\"n_read\":77}");
        var result = await Client(handler).RestoreSlotAsync(1, "a.bin", default);
        Assert.Equal(77, result.NRestored);
    }

    [Fact]
    public async Task RestoreSlotAsync_tolerates_non_json_body_as_success()
    {
        var handler = new JsonHandler(null);
        var result = await Client(handler).RestoreSlotAsync(1, "a.bin", default);
        Assert.Null(result.NRestored);
        Assert.Null(result.RestoreMs);
    }

    [Fact]
    public async Task EraseSlotAsync_posts_erase_action()
    {
        var handler = new JsonHandler(null);
        await Client(handler).EraseSlotAsync(3, default);
        Assert.Equal("/slots/3", handler.Uri!.AbsolutePath);
        Assert.Equal("action=erase", handler.Uri.Query.TrimStart('?'));
    }

    [Fact]
    public async Task SaveSlotAsync_throws_media_specific_exception_on_501_media_error()
    {
        var handler = new JsonHandler(
            "{\"error\":{\"code\":501,\"message\":\"This operation is not supported while the slot holds image/audio tokens (a pure-text prefix is supported)\",\"type\":\"not_supported_error\"}}",
            HttpStatusCode.NotImplemented);

        var ex = await Assert.ThrowsAsync<LlamaSlotHasMediaException>(
            () => Client(handler).SaveSlotAsync(0, "a.bin", default));
        Assert.Contains("画像/音声", ex.Message);
    }

    [Fact]
    public async Task EraseSlotAsync_throws_media_specific_exception_on_501_media_error()
    {
        var handler = new JsonHandler(
            "{\"error\":{\"code\":501,\"message\":\"This operation is not supported while the slot holds image/audio tokens (a pure-text prefix is supported)\"}}",
            HttpStatusCode.NotImplemented);

        await Assert.ThrowsAsync<LlamaSlotHasMediaException>(
            () => Client(handler).EraseSlotAsync(1, default));
    }

    [Fact]
    public async Task SaveSlotAsync_keeps_generic_failure_for_501_without_slot_save_path()
    {
        var handler = new JsonHandler(
            "{\"error\":{\"code\":501,\"message\":\"This server does not support slots action. Start it with `--slot-save-path`\"}}",
            HttpStatusCode.NotImplemented);

        var ex = await Assert.ThrowsAsync<LlmRequestException>(
            () => Client(handler).SaveSlotAsync(0, "a.bin", default));
        Assert.Equal(LlmFailureKind.HttpStatus, ex.Kind);
    }

    [Fact]
    public async Task GetSlotsAsync_parses_id_and_prompt()
    {
        var handler = new JsonHandler("[{\"id\":0,\"prompt\":\"hello\"},{\"id\":1,\"prompt\":null}]");
        var slots = await Client(handler).GetSlotsAsync(default);
        Assert.Equal(2, slots.Count);
        Assert.Equal(0, slots[0].Id);
        Assert.Equal("hello", slots[0].Prompt);
        Assert.Null(slots[1].Prompt);
    }

    [Fact]
    public async Task GetSlotsAsync_parses_id_task_and_tolerates_absence()
    {
        var handler = new JsonHandler("[{\"id\":0,\"id_task\":25,\"n_prompt_tokens\":27},{\"id\":1}]");
        var slots = await Client(handler).GetSlotsAsync(default);
        Assert.Equal(25, slots[0].IdTask);
        Assert.Null(slots[0].Prompt);
        Assert.Null(slots[1].IdTask);
    }

    [Fact]
    public async Task IsHealthyAsync_true_on_200()
    {
        var handler = new JsonHandler("{\"status\":\"ok\"}");
        Assert.True(await Client(handler).IsHealthyAsync(default));
    }

    [Fact]
    public async Task IsHealthyAsync_false_on_non_success()
    {
        var handler = new JsonHandler(null, HttpStatusCode.ServiceUnavailable);
        Assert.False(await Client(handler).IsHealthyAsync(default));
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => throw new HttpRequestException("connection refused");
    }

    [Fact]
    public async Task IsHealthyAsync_false_on_connection_exception()
    {
        Assert.False(await Client(new ThrowingHandler()).IsHealthyAsync(default));
    }

    [Fact]
    public async Task Non_success_status_throws_with_detail()
    {
        var handler = new JsonHandler("boom", HttpStatusCode.InternalServerError);
        var ex = await Assert.ThrowsAsync<LlmRequestException>(() => Client(handler).ChatStreamAsync(
            "m", [new LlmChatMessage("user", "hi")], tools: null, reasoningEffort: null, idSlot: 0, onDelta: null, ct: default));
        Assert.Contains("HTTP 500", ex.Message);
        Assert.Equal(LlmFailureKind.HttpStatus, ex.Kind);
    }
}
