using System.Net;
using System.Text;
using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmStreamingClientTests
{
    private static readonly LlmProviderConfig Provider =
        new(1, "fake", LlmProviderKind.OpenAiCompatible, "http://x/v1", null, 0, [new LlmModelInfo("m", false)]);
    private static readonly LlmProviderConfig Ollama =
        new(2, "ollama", LlmProviderKind.Ollama, "http://x/v1", null, 0, [new LlmModelInfo("m", false)]);
    private static readonly LlmProviderConfig OpenAi =
        new(3, "openai", LlmProviderKind.OpenAi, "http://x/v1", null, 0, [new LlmModelInfo("m", false)]);

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private sealed class SseHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/event-stream"),
            });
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

    private sealed class CapturingNdjsonHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }
        public string? Path { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            Path = request.RequestUri!.AbsolutePath;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"message\":{\"role\":\"assistant\",\"content\":\"はい\"},\"done\":true,\"done_reason\":\"stop\"}\n",
                    Encoding.UTF8, "application/x-ndjson"),
            };
        }
    }

    private sealed class OllamaApiHandler(string? psJson = null, string? showJson = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = path.EndsWith("/api/ps", StringComparison.Ordinal) ? psJson
                : path.EndsWith("/api/show", StringComparison.Ordinal) ? showJson : null;
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class BlockingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BlockingStream()) });
    }

    private sealed class ErrorHandler(string body = "boom", HttpStatusCode status = HttpStatusCode.InternalServerError) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }

    private sealed class BlockingStream : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class DelayedChunkStream(params (TimeSpan Delay, string Text)[] chunks) : Stream
    {
        private int _index;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_index >= chunks.Length)
            {
                await Task.Delay(Timeout.Infinite, ct);
                return 0;
            }
            var (delay, text) = chunks[_index++];
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, ct);
            var bytes = Encoding.UTF8.GetBytes(text);
            bytes.CopyTo(buffer);
            return bytes.Length;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class DelayedChunkHandler(params (TimeSpan Delay, string Text)[] chunks) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new DelayedChunkStream(chunks)) });
    }

    private static OpenAiCompatibleClient Client(HttpMessageHandler handler, LlmClientOptions? opts = null) =>
        new(new StubFactory(handler), opts);

    [Fact]
    public async Task Assembles_streamed_content_and_invokes_delta_callback()
    {
        const string sse =
            "data: {\"choices\":[{\"delta\":{\"content\":\"こん\"}}]}\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"にちは\"}}]}\n" +
            "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n" +
            "data: [DONE]\n";
        var deltas = new List<string>();
        void Collect(LlmDelta d) => deltas.Add(d.Text);

        var result = await Client(new SseHandler(sse)).ChatStreamAsync(
            Provider, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null,
            onDelta: Collect, ct: default);

        Assert.Equal("こんにちは", result.Content);
        Assert.Equal("stop", result.FinishReason);
        Assert.Equal(["こん", "にちは"], deltas);
        Assert.Empty(result.ToolCalls);
    }

    [Fact]
    public async Task 縮退した短い完了応答も完了時の無条件検査で弾く()
    {
        const string sse =
            "data: {\"choices\":[{\"delta\":{\"content\":\"<|im_start|>a<|im_sep|>b<|im_end|>\"},\"finish_reason\":\"stop\"}]}\n" +
            "data: [DONE]\n";

        var ex = await Assert.ThrowsAsync<LlmRequestException>(() => Client(new SseHandler(sse)).ChatStreamAsync(
            Provider, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default));
        Assert.Equal(LlmFailureKind.Degenerated, ex.Kind);
    }

    [Fact]
    public async Task Captures_prompt_tokens_from_sse_usage_chunk()
    {
        const string sse =
            "data: {\"choices\":[{\"delta\":{\"content\":\"はい\"},\"finish_reason\":\"stop\"}]}\n" +
            "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":1234,\"completion_tokens\":5}}\n" +
            "data: [DONE]\n";

        var result = await Client(new SseHandler(sse)).ChatStreamAsync(
            Provider, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default);

        Assert.Equal(1234, result.PromptTokens);
    }

    [Fact]
    public async Task Sends_stream_options_include_usage_on_v1()
    {
        var handler = new CapturingSseHandler();
        await Client(handler).ChatStreamAsync(Provider, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default);
        Assert.Contains("stream_options", handler.Body);
        Assert.Contains("include_usage", handler.Body);
    }

    private static readonly LlmToolSpec[] NoopTool = [new LlmToolSpec("noop", "終端", new { type = "object" })];

    [Fact]
    public async Task ToolChoice_sends_tool_choice_and_max_tokens_on_v1_and_reports_applied()
    {
        var handler = new CapturingSseHandler();
        var result = await Client(handler).ChatStreamAsync(Provider, "m", [new LlmChatMessage("user", "hi")], NoopTool,
            keepAlive: null, reasoningEffort: null, onDelta: null, LlmToolChoice.Required(2048), ct: default);
        Assert.Contains("\"tool_choice\":\"required\"", handler.Body);
        Assert.Contains("\"max_tokens\":2048", handler.Body);
        Assert.True(result.ToolChoiceApplied);

        var openAi = new CapturingSseHandler();
        var real = await Client(openAi).ChatStreamAsync(OpenAi, "m", [new LlmChatMessage("user", "hi")], NoopTool,
            keepAlive: null, reasoningEffort: null, onDelta: null, LlmToolChoice.Required(512), ct: default);
        Assert.Contains("\"tool_choice\":\"required\"", openAi.Body);
        Assert.True(real.ToolChoiceApplied);
    }

    [Fact]
    public async Task ToolChoice_is_not_sent_without_tools()
    {
        var handler = new CapturingSseHandler();
        var result = await Client(handler).ChatStreamAsync(Provider, "m", [new LlmChatMessage("user", "hi")], tools: null,
            keepAlive: null, reasoningEffort: null, onDelta: null, LlmToolChoice.Required(2048), ct: default);
        Assert.DoesNotContain("tool_choice", handler.Body);
        Assert.DoesNotContain("max_tokens", handler.Body);
        Assert.False(result.ToolChoiceApplied);
    }

    [Fact]
    public async Task ToolChoice_on_ollama_native_sends_only_num_predict_and_is_not_applied()
    {
        var handler = new CapturingNdjsonHandler();
        var result = await Client(handler).ChatStreamAsync(Ollama, "m", [new LlmChatMessage("user", "hi")], NoopTool,
            keepAlive: null, reasoningEffort: null, onDelta: null, LlmToolChoice.Required(2048), ct: default);
        Assert.Equal("/api/chat", handler.Path);
        Assert.DoesNotContain("tool_choice", handler.Body);
        Assert.Contains("\"num_predict\":2048", handler.Body);
        Assert.False(result.ToolChoiceApplied);
    }

    [Fact]
    public async Task OpenAi_with_tools_defaults_reasoning_effort_to_none()
    {
        var handler = new CapturingSseHandler();
        var tools = new[] { new LlmToolSpec("read_stock", "在庫一覧", new { type = "object" }) };
        await Client(handler).ChatStreamAsync(OpenAi, "m", [new LlmChatMessage("user", "hi")], tools, keepAlive: null, onDelta: null, ct: default);
        Assert.Contains("\"reasoning_effort\":\"none\"", handler.Body);
    }

    [Fact]
    public async Task OpenAi_forwards_explicit_reasoning_effort()
    {
        var handler = new CapturingSseHandler();
        await Client(handler).ChatStreamAsync(OpenAi, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null,
            reasoningEffort: "low", onDelta: null, ct: default);
        Assert.Contains("\"reasoning_effort\":\"low\"", handler.Body);
    }

    [Fact]
    public async Task OpenAi_without_tools_omits_reasoning_effort_when_unspecified()
    {
        var handler = new CapturingSseHandler();
        await Client(handler).ChatStreamAsync(OpenAi, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default);
        Assert.DoesNotContain("reasoning_effort", handler.Body);
    }

    [Fact]
    public async Task OpenAiCompatible_never_sends_reasoning_effort()
    {
        var handler = new CapturingSseHandler();
        var tools = new[] { new LlmToolSpec("read_stock", "在庫一覧", new { type = "object" }) };
        await Client(handler).ChatStreamAsync(Provider, "m", [new LlmChatMessage("user", "hi")], tools, keepAlive: null,
            reasoningEffort: "none", onDelta: null, ct: default);
        Assert.DoesNotContain("reasoning_effort", handler.Body);
    }

    [Fact]
    public async Task OpenAiCompatible_forwards_reasoning_content()
    {
        var handler = new CapturingSseHandler();
        await Client(handler).ChatStreamAsync(Provider, "m",
            [new LlmChatMessage("assistant", null, [new LlmToolCall("c1", "read_stock", "{}")], Reasoning: "見てくるね")],
            tools: null, keepAlive: null, onDelta: null, ct: default);
        Assert.Contains("reasoning_content", handler.Body);
    }

    [Fact]
    public async Task OpenAi_never_sends_reasoning_content()
    {
        var handler = new CapturingSseHandler();
        await Client(handler).ChatStreamAsync(OpenAi, "m",
            [new LlmChatMessage("assistant", null, [new LlmToolCall("c1", "read_stock", "{}")], Reasoning: "見てくるね")],
            tools: null, keepAlive: null, onDelta: null, ct: default);
        Assert.DoesNotContain("reasoning_content", handler.Body);
        Assert.DoesNotContain("見てくるね", handler.Body);
    }

    private sealed class RetryProbeHandler(string errorBody) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            if (Bodies.Count == 1)
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(errorBody) };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "data: {\"choices\":[{\"delta\":{\"content\":\"はい\"},\"finish_reason\":\"stop\"}]}\n",
                    Encoding.UTF8, "text/event-stream"),
            };
        }
    }

    [Fact]
    public async Task OpenAi_retries_without_reasoning_effort_when_param_rejected()
    {
        var handler = new RetryProbeHandler(
            "{\"error\":{\"message\":\"Unsupported parameter: 'reasoning_effort' is not supported with this model.\",\"param\":\"reasoning_effort\"}}");
        var tools = new[] { new LlmToolSpec("read_stock", "在庫一覧", new { type = "object" }) };

        var result = await Client(handler).ChatStreamAsync(OpenAi, "m", [new LlmChatMessage("user", "hi")], tools, keepAlive: null, onDelta: null, ct: default);

        Assert.Equal("はい", result.Content);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.Contains("reasoning_effort", handler.Bodies[0]);
        Assert.DoesNotContain("reasoning_effort", handler.Bodies[1]);
    }

    [Fact]
    public async Task OpenAi_retries_with_none_when_default_reasoning_rejected()
    {
        var handler = new RetryProbeHandler(
            "{\"error\":{\"message\":\"Function tools with reasoning_effort are not supported for this model in /v1/chat/completions. To use function tools, use /v1/responses or set reasoning_effort to 'none'.\",\"param\":\"reasoning_effort\"}}");

        var result = await Client(handler).ChatStreamAsync(OpenAi, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default);

        Assert.Equal("はい", result.Content);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.DoesNotContain("reasoning_effort", handler.Bodies[0]);
        Assert.Contains("\"reasoning_effort\":\"none\"", handler.Bodies[1]);
    }

    [Fact]
    public async Task OpenAi_does_not_retry_on_unrelated_400()
    {
        var handler = new RetryProbeHandler("{\"error\":{\"message\":\"Invalid value for 'messages'.\"}}");
        await Assert.ThrowsAsync<LlmRequestException>(() => Client(handler).ChatStreamAsync(
            OpenAi, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default));
        Assert.Single(handler.Bodies);
    }

    [Fact]
    public async Task OpenAiCompatible_does_not_toggle_retry()
    {
        var handler = new RetryProbeHandler("{\"error\":{\"message\":\"reasoning_effort is not supported\"}}");
        await Assert.ThrowsAsync<LlmRequestException>(() => Client(handler).ChatStreamAsync(
            Provider, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default));
        Assert.Single(handler.Bodies);
    }

    [Fact]
    public async Task ChatWithJsonSchema_sends_response_format_json_schema_on_v1()
    {
        var handler = new CapturingSseHandler();
        object schema = new { type = "object", properties = new { ok = new { type = "boolean" } } };
        await Client(handler).ChatWithJsonSchemaAsync(Provider, "m", [new LlmChatMessage("user", "hi")], schema);
        Assert.Contains("\"response_format\"", handler.Body);
        Assert.Contains("\"json_schema\"", handler.Body);
        Assert.Contains("\"ok\"", handler.Body);
    }

    [Fact]
    public async Task ChatWithJsonSchema_sends_format_on_ollama_native()
    {
        var handler = new CapturingNdjsonHandler();
        object schema = new { type = "object", properties = new { ok = new { type = "boolean" } } };
        await Client(handler).ChatWithJsonSchemaAsync(Ollama, "m", [new LlmChatMessage("user", "hi")], schema);
        Assert.Contains("\"format\"", handler.Body);
        Assert.Contains("\"ok\"", handler.Body);
        Assert.DoesNotContain("response_format", handler.Body);
    }

    [Fact]
    public async Task ChatWithJsonSchema_preserves_no_think_on_ollama_native()
    {
        var handler = new CapturingNdjsonHandler();
        object schema = new { type = "object", properties = new { ok = new { type = "boolean" } } };
        await Client(handler).ChatWithJsonSchemaAsync(Ollama, "m", [new LlmChatMessage("user", "hi")], schema, reasoningEffort: "none");
        Assert.Contains("\"think\":false", handler.Body);
    }

    [Fact]
    public async Task GetModelContext_prefers_live_ps_context_length()
    {
        var handler = new OllamaApiHandler(psJson: "{\"models\":[{\"name\":\"m\",\"context_length\":4096}]}",
            showJson: "{\"parameters\":\"num_ctx 8192\"}");
        Assert.Equal(4096, await Client(handler).GetModelContextTokensAsync(Ollama, "m"));
    }

    [Fact]
    public async Task GetModelContext_does_not_use_another_loaded_models_length()
    {
        var handler = new OllamaApiHandler(psJson: "{\"models\":[{\"name\":\"other:8b\",\"model\":\"other:8b\",\"context_length\":32768}]}",
            showJson: "{\"parameters\":\"num_ctx 4096\"}");
        Assert.Equal(4096, await Client(handler).GetModelContextTokensAsync(Ollama, "m"));
    }

    [Theory]
    [InlineData("m", "m:latest")]
    [InlineData("m:latest", "m")]
    [InlineData("M:8B", "m:8b")]
    [InlineData("hf.co/org/m", "hf.co/org/m:latest")]
    public async Task GetModelContext_matches_names_that_differ_only_by_default_tag_or_case(string asked, string loaded)
    {
        var handler = new OllamaApiHandler(psJson: "{\"models\":[{\"name\":\"" + loaded + "\",\"context_length\":4096}]}",
            showJson: "{\"parameters\":\"num_ctx 8192\"}");
        Assert.Equal(4096, await Client(handler).GetModelContextTokensAsync(Ollama, asked));
    }

    [Theory]
    [InlineData("m:8b", "m:4b")]
    [InlineData("m", "m:8b")]
    [InlineData("org/m", "m")]
    public void SameOllamaModel_keeps_different_tags_and_names_apart(string a, string b)
    {
        Assert.False(OpenAiCompatibleClient.SameOllamaModel(a, b));
    }

    [Fact]
    public async Task GetModelContext_falls_back_to_show_num_ctx_when_not_loaded()
    {
        var handler = new OllamaApiHandler(psJson: "{\"models\":[]}", showJson: "{\"parameters\":\"num_ctx 8192\\nstop x\"}");
        Assert.Equal(8192, await Client(handler).GetModelContextTokensAsync(Ollama, "m"));
    }

    [Fact]
    public async Task GetModelContext_ignores_model_info_max_and_returns_null()
    {
        var handler = new OllamaApiHandler(psJson: "{\"models\":[]}", showJson: "{\"model_info\":{\"qwen2.context_length\":131072}}");
        Assert.Null(await Client(handler).GetModelContextTokensAsync(Ollama, "m"));
    }

    [Fact]
    public async Task GetModelContext_returns_null_for_non_ollama()
    {
        Assert.Null(await Client(new OllamaApiHandler()).GetModelContextTokensAsync(Provider, "m"));
    }

    [Fact]
    public async Task Captures_prompt_tokens_from_ollama_done_chunk()
    {
        const string ndjson =
            "{\"message\":{\"role\":\"assistant\",\"content\":\"はい\"},\"done\":false}\n" +
            "{\"message\":{\"role\":\"assistant\",\"content\":\"\"},\"done\":true,\"done_reason\":\"stop\",\"prompt_eval_count\":987}\n";

        var result = await Client(new SseHandler(ndjson)).ChatStreamAsync(
            Ollama, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default);

        Assert.Equal(987, result.PromptTokens);
    }

    [Fact]
    public async Task Captures_reasoning_field_separately_from_content()
    {
        const string sse =
            "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"考え中\"}}]}\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"答え\"},\"finish_reason\":\"stop\"}]}\n" +
            "data: [DONE]\n";

        var result = await Client(new SseHandler(sse)).ChatStreamAsync(
            Provider, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default);

        Assert.Equal("答え", result.Content);
        Assert.Equal("考え中", result.Reasoning);
    }

    [Fact]
    public async Task Merges_tool_call_argument_fragments_across_chunks()
    {
        const string sse =
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"function\":{\"name\":\"open_valve\",\"arguments\":\"\"}}]}}]}\n" +
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"{\\\"sec\"}}]}}]}\n" +
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"onds\\\":5}\"}}]}}]}\n" +
            "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"tool_calls\"}]}\n" +
            "data: [DONE]\n";

        var result = await Client(new SseHandler(sse)).ChatStreamAsync(
            Provider, "m", [new LlmChatMessage("user", "返却して")], tools: null, keepAlive: null,
            onDelta: null, ct: default);

        var call = Assert.Single(result.ToolCalls);
        Assert.Equal("open_valve", call.Name);
        Assert.Equal("call_1", call.Id);
        Assert.Equal("{\"seconds\":5}", call.ArgumentsJson);
        Assert.Equal("tool_calls", result.FinishReason);
    }

    [Fact]
    public async Task Premature_eof_without_completion_signal_is_a_failure()
    {
        const string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"途中\"}}]}\n";
        var ex = await Assert.ThrowsAsync<LlmRequestException>(() => Client(new SseHandler(sse)).ChatStreamAsync(
            Provider, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default));
        Assert.Contains("完了 signal", ex.Message);
    }

    [Fact]
    public async Task Finish_reason_without_done_is_accepted()
    {
        const string sse =
            "data: {\"choices\":[{\"delta\":{\"content\":\"はい\"},\"finish_reason\":\"stop\"}]}\n";
        var result = await Client(new SseHandler(sse)).ChatStreamAsync(
            Provider, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default);
        Assert.Equal("はい", result.Content);
        Assert.Equal("stop", result.FinishReason);
    }

    [Fact]
    public async Task Non_success_status_throws_with_detail()
    {
        var ex = await Assert.ThrowsAsync<LlmRequestException>(() => Client(new ErrorHandler()).ChatStreamAsync(
            Provider, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default));
        Assert.Contains("HTTP 500", ex.Message);
        Assert.Contains("boom", ex.Message);
        Assert.Equal(LlmFailureKind.HttpStatus, ex.Kind);
    }

    [Theory]
    [InlineData("llama_decode failed: 'NoKvSlot'")]
    [InlineData("This model's maximum context length is 4096 tokens")]
    [InlineData("input prompt is too long for the n_ctx")]
    public async Task Context_overflow_body_is_classified_as_ContextOverflow(string body)
    {
        var ex = await Assert.ThrowsAsync<LlmRequestException>(() => Client(new ErrorHandler(body)).ChatStreamAsync(
            Provider, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default));
        Assert.Equal(LlmFailureKind.ContextOverflow, ex.Kind);
    }

    [Fact]
    public async Task Ollama_uses_native_endpoint_with_images_and_think()
    {
        var handler = new CapturingNdjsonHandler();
        await Client(handler).ChatStreamAsync(
            Ollama, "m",
            [new LlmChatMessage("user", "見て", ImageDataUrls: ["data:image/png;base64,QUJD"])],
            tools: null, keepAlive: "5m", reasoningEffort: "none", onDelta: null, ct: default);

        Assert.Equal("/api/chat", handler.Path);
        Assert.NotNull(handler.Body);
        Assert.Contains("\"images\":[\"QUJD\"]", handler.Body);
        Assert.Contains("\"think\":false", handler.Body);
        Assert.Contains("\"keep_alive\":\"5m\"", handler.Body);
        Assert.DoesNotContain("reasoning_effort", handler.Body);
    }

    [Fact]
    public async Task Ollama_native_tool_result_carries_tool_name()
    {
        var handler = new CapturingNdjsonHandler();
        await Client(handler).ChatStreamAsync(
            Ollama, "m",
            [
                new LlmChatMessage("user", "様子は？"),
                new LlmChatMessage("assistant", null, [new LlmToolCall("c1", "get_latest_image", "{}")]),
                new LlmChatMessage("tool", "入口の画像を添付", ToolCallId: "c1", ToolName: "get_latest_image"),
            ],
            tools: null, keepAlive: null, onDelta: null, ct: default);

        Assert.NotNull(handler.Body);
        Assert.Contains("\"tool_name\":\"get_latest_image\"", handler.Body);
        Assert.DoesNotContain("tool_call_id", handler.Body);
    }

    [Fact]
    public async Task Ollama_native_assembles_content_and_thinking()
    {
        const string ndjson =
            "{\"message\":{\"role\":\"assistant\",\"thinking\":\"考え\",\"content\":\"\"},\"done\":false}\n" +
            "{\"message\":{\"role\":\"assistant\",\"content\":\"はい\"},\"done\":true,\"done_reason\":\"stop\"}\n";

        var result = await Client(new SseHandler(ndjson)).ChatStreamAsync(
            Ollama, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default);

        Assert.Equal("はい", result.Content);
        Assert.Equal("考え", result.Reasoning);
        Assert.Equal("stop", result.FinishReason);
    }

    [Fact]
    public async Task Ollama_native_parses_tool_calls_with_object_arguments()
    {
        const string ndjson =
            "{\"message\":{\"role\":\"assistant\",\"tool_calls\":[{\"function\":{\"name\":\"open_valve\",\"arguments\":{\"seconds\":5}}}]},\"done\":true,\"done_reason\":\"tool_calls\"}\n";

        var result = await Client(new SseHandler(ndjson)).ChatStreamAsync(
            Ollama, "m", [new LlmChatMessage("user", "返却")], tools: null, keepAlive: null, onDelta: null, ct: default);

        var call = Assert.Single(result.ToolCalls);
        Assert.Equal("open_valve", call.Name);
        Assert.Contains("\"seconds\"", call.ArgumentsJson);
    }

    [Fact]
    public async Task Ollama_native_eof_without_done_is_a_failure()
    {
        const string ndjson = "{\"message\":{\"role\":\"assistant\",\"content\":\"途中\"},\"done\":false}\n";
        var ex = await Assert.ThrowsAsync<LlmRequestException>(() => Client(new SseHandler(ndjson)).ChatStreamAsync(
            Ollama, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default));
        Assert.Contains("完了 signal", ex.Message);
    }

    [Fact]
    public async Task Idle_silence_beyond_timeout_aborts_as_unresponsive()
    {
        var opts = new LlmClientOptions { FirstTokenTimeout = TimeSpan.FromMilliseconds(150) };
        var ex = await Assert.ThrowsAsync<LlmRequestException>(() => Client(new BlockingHandler(), opts).ChatStreamAsync(
            Provider, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default));
        Assert.Contains("最初の応答", ex.Message);
    }

    [Fact]
    public async Task Delay_before_first_token_within_FirstTokenTimeout_is_not_aborted_even_beyond_IdleTimeout()
    {
        var opts = new LlmClientOptions { IdleTimeout = TimeSpan.FromMilliseconds(50), FirstTokenTimeout = TimeSpan.FromSeconds(2) };
        var handler = new DelayedChunkHandler(
            (TimeSpan.FromMilliseconds(250), "data: {\"choices\":[{\"delta\":{\"content\":\"はい\"},\"finish_reason\":\"stop\"}]}\n"),
            (TimeSpan.Zero, "data: [DONE]\n"));

        var result = await Client(handler, opts).ChatStreamAsync(
            Provider, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default);

        Assert.Equal("はい", result.Content);
    }

    [Fact]
    public async Task Idle_after_first_token_uses_IdleTimeout_not_FirstTokenTimeout()
    {
        var opts = new LlmClientOptions { IdleTimeout = TimeSpan.FromMilliseconds(100), FirstTokenTimeout = TimeSpan.FromSeconds(5) };
        var handler = new DelayedChunkHandler(
            (TimeSpan.Zero, "data: {\"choices\":[{\"delta\":{\"content\":\"は\"}}]}\n"));

        var ex = await Assert.ThrowsAsync<LlmRequestException>(() => Client(handler, opts).ChatStreamAsync(
            Provider, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default));
        Assert.Contains("無反応", ex.Message);
        Assert.Equal(LlmFailureKind.Timeout, ex.Kind);
        Assert.False(LlmRouter.IsReachabilityFailure(ex));
    }

    [Fact]
    public void FirstTokenTimeout_defaults_to_600_seconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(600), new LlmClientOptions().FirstTokenTimeout);
    }

    [Fact]
    public async Task Heartbeat_lines_do_not_extend_FirstTokenTimeout()
    {
        var opts = new LlmClientOptions { FirstTokenTimeout = TimeSpan.FromMilliseconds(400) };
        var chunks = Enumerable.Repeat((TimeSpan.FromMilliseconds(100), ": keepalive\n"), 200).ToArray();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        var ex = await Assert.ThrowsAsync<LlmRequestException>(() => Client(new DelayedChunkHandler(chunks), opts).ChatStreamAsync(
            Provider, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: default));

        sw.Stop();
        Assert.Contains("最初の応答", ex.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(8), $"締切が行受信で延長されている（経過 {sw.Elapsed}）");
    }

    [Fact]
    public async Task External_cancellation_is_not_swallowed_as_idle()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(new BlockingHandler()).ChatStreamAsync(
            Provider, "m", [new LlmChatMessage("user", "hi")], tools: null, keepAlive: null, onDelta: null, ct: cts.Token));
    }
}
