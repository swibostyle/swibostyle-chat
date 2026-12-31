using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using SwiboStyle.Chat.Llm.Health;

namespace SwiboStyle.Chat.Llm;

/// <summary>モデルが要求したツール呼び出し（引数は JSON の文字列）。</summary>
public sealed record LlmToolCall(string Id, string Name, string ArgumentsJson);

/// <summary>モデルに渡すツールの定義。ParametersSchema は JSON Schema。</summary>
public sealed record LlmToolSpec(string Name, string Description, object ParametersSchema);

/// <summary>
/// チャットの 1 メッセージ。
/// <see cref="Reasoning"/> はツールを呼ぶ前の思考で、<c>reasoning_content</c> として送る。<see cref="ToolCalls"/> を持つメッセージには <see cref="Content"/> を入れない（テンプレートによっては本文がツールの結果の後ろに描画され、同じ呼び出しが繰り返される）。
/// </summary>
public sealed record LlmChatMessage(
    string Role,
    string? Content = null,
    IReadOnlyList<LlmToolCall>? ToolCalls = null,
    string? ToolCallId = null,
    IReadOnlyList<string>? ImageDataUrls = null,
    string? ToolName = null,
    string? Reasoning = null);

/// <summary>チャットの応答。PromptTokens はサーバが報告した値。ToolChoiceApplied は <c>tool_choice</c> を実際に送ったか。ExtrasApplied と ExtrasRefused は、Runner で載せた鍵と載せなかった鍵。</summary>
public sealed record LlmChatResult(string? Content, IReadOnlyList<LlmToolCall> ToolCalls, string? FinishReason, string? Reasoning = null, bool ThinkingTruncated = false, int? PromptTokens = null, OllamaServerStats? ServerStats = null, bool ToolChoiceApplied = false, IReadOnlyList<string>? ExtrasApplied = null, IReadOnlyList<string>? ExtrasRefused = null);

/// <summary><c>tool_choice</c> の指定と、一緒に送る生成の上限。強制された呼び出しが終わらない場合の保険なので、必ず対で送る。</summary>
public sealed record LlmToolChoice(string Mode, int MaxTokens)
{
    /// <summary>何かの関数を必ず呼ばせる指定。</summary>
    public static LlmToolChoice Required(int maxTokens) => new("required", maxTokens);
}

/// <summary>Ollama の統計。時間はナノ秒。</summary>
public sealed record OllamaServerStats(long? LoadDurationNs, int? PromptEvalCount, long? PromptEvalDurationNs, int? EvalCount, long? EvalDurationNs, long? TotalDurationNs);

/// <summary>補完の結果。</summary>
public sealed record LlmCompletion(string ProviderName, string Model, string Content);

/// <summary>チャット補完のクライアント。</summary>
public interface ILlmClient
{
    /// <summary>1 回のチャットを実行する。</summary>
    Task<LlmChatResult> ChatAsync(
        LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default);

    /// <summary>提供されるモデルの一覧。</summary>
    Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default);
}

/// <summary>実効のコンテキスト長を取れる、任意の能力。</summary>
public interface IModelContextProbe
{
    /// <summary>モデルのコンテキスト長（取れなければ null）。</summary>
    Task<int?> GetModelContextTokensAsync(LlmProviderConfig provider, string model, CancellationToken ct = default);
}

/// <summary>構造化出力の、任意の能力。非対応なら通常の呼び出しになる。</summary>
public interface IJsonSchemaClient
{
    /// <summary>jsonSchema に従う応答を得る。reasoningEffort は <see cref="ILlmStreamingClient.ChatStreamAsync"/> と同じ。</summary>
    Task<LlmChatResult> ChatWithJsonSchemaAsync(
        LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
        object jsonSchema, string? keepAlive = null, string? reasoningEffort = null, CancellationToken ct = default);
}

/// <summary>ストリーミング対応のクライアント。無音が続けば打ち切る。</summary>
public interface ILlmStreamingClient : ILlmClient
{
    /// <summary>reasoningEffort は high・medium・low・none。null はモデルの既定。</summary>
    Task<LlmChatResult> ChatStreamAsync(
        LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolSpec>? tools, string? keepAlive, string? reasoningEffort, Action<LlmDelta>? onDelta, CancellationToken ct);
}

/// <summary><c>tool_choice</c> を送れる、任意の能力。</summary>
public interface IToolChoiceClient
{
    /// <summary><c>tool_choice</c> を指定してチャットを実行する。</summary>
    Task<LlmChatResult> ChatStreamAsync(
        LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolSpec>? tools, string? keepAlive, string? reasoningEffort, Action<LlmDelta>? onDelta,
        LlmToolChoice toolChoice, CancellationToken ct);
}

/// <summary>クライアントの動作の設定。</summary>
public sealed class LlmClientOptions
{
    /// <summary>最初のトークンのあとの、無音の上限。</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(180);

    /// <summary>送信から最初のトークンまでの上限。読み込みやプリフィルの間は何も届かないので、長くする。</summary>
    public TimeSpan FirstTokenTimeout { get; set; } = TimeSpan.FromSeconds(600);

    /// <summary>答えに達しない思考の時間の上限。分量の条件と合わせて効く。0 で無効。</summary>
    public TimeSpan ThinkingBudget { get; set; } = TimeSpan.FromSeconds(600);

    /// <summary>答えに達しない思考の文字数の上限。0 で無効。</summary>
    public int ThinkingCharBudget { get; set; } = 12000;

    /// <summary>ストリーミング用の HttpClient の名前。</summary>
    public const string HttpClientName = "swibochat-llm-stream";
}

/// <summary>OpenAI 互換の API と Ollama の API を呼ぶ実装。</summary>
public sealed class OpenAiCompatibleClient(IHttpClientFactory httpFactory, LlmClientOptions? options = null, ProviderHealthRegistry? health = null) : ILlmStreamingClient, IModelContextProbe, IJsonSchemaClient, IToolChoiceClient
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    private readonly LlmClientOptions _options = options ?? new LlmClientOptions();

    /// <summary>ストリーミング実装に委譲する。</summary>
    public Task<LlmChatResult> ChatAsync(
        LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        => ChatStreamAsync(provider, model, messages, tools, keepAlive, reasoningEffort: null, onDelta: null, ct);

    /// <inheritdoc />
    public Task<LlmChatResult> ChatStreamAsync(
        LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolSpec>? tools, string? keepAlive, string? reasoningEffort = null, Action<LlmDelta>? onDelta = null, CancellationToken ct = default)
        => ChatCoreAsync(provider, model, messages, tools, keepAlive, reasoningEffort, onDelta, jsonSchema: null, ct);

    /// <summary><c>tool_choice</c> つき。Ollama には生成の上限だけを送る。</summary>
    public Task<LlmChatResult> ChatStreamAsync(
        LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolSpec>? tools, string? keepAlive, string? reasoningEffort, Action<LlmDelta>? onDelta,
        LlmToolChoice toolChoice, CancellationToken ct)
        => ChatCoreAsync(provider, model, messages, tools, keepAlive, reasoningEffort, onDelta, jsonSchema: null, ct, toolChoice);

    /// <summary>構造化出力。ツールとは併用しない。</summary>
    public Task<LlmChatResult> ChatWithJsonSchemaAsync(
        LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
        object jsonSchema, string? keepAlive = null, string? reasoningEffort = null, CancellationToken ct = default)
        => ChatCoreAsync(provider, model, messages, tools: null, keepAlive, reasoningEffort, onDelta: null, jsonSchema, ct);

    private async Task<LlmChatResult> ChatCoreAsync(
        LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolSpec>? tools, string? keepAlive, string? reasoningEffort, Action<LlmDelta>? onDelta, object? jsonSchema, CancellationToken ct,
        LlmToolChoice? toolChoice = null)
    {
        // Ollama は専用の <c>/api/chat</c> を使う。互換の API は画像の入力に失敗しやすいため。
        if (provider.Kind == LlmProviderKind.Ollama)
            return await ChatStreamOllamaAsync(provider, model, messages, tools, keepAlive, reasoningEffort, onDelta, jsonSchema, ct, toolChoice?.MaxTokens);

        var body = new Dictionary<string, object?>
        {
            ["model"] = model,
            // <c>reasoning_content</c> は互換サーバにだけ送る。OpenAI は未知の欄を拒否しうる。
            ["messages"] = messages.Select(m => MapMessage(m, provider.Kind == LlmProviderKind.OpenAiCompatible)).ToArray(),
            ["stream"] = true,
            ["stream_options"] = new { include_usage = true },
        };
        if (tools is { Count: > 0 })
        {
            body["tools"] = tools.Select(t => new
            {
                type = "function",
                function = new { name = t.Name, description = t.Description, parameters = t.ParametersSchema },
            }).ToArray();
        }
        // <c>tool_choice</c> はツールがあるときだけ送る。
        var toolChoiceApplied = false;
        if (toolChoice is not null && tools is { Count: > 0 })
        {
            body["tool_choice"] = toolChoice.Mode;
            body["max_tokens"] = toolChoice.MaxTokens;
            toolChoiceApplied = true;
        }
        if (jsonSchema is not null)
        {
            body["response_format"] = JsonSchemaEnvelope.Create(jsonSchema);
        }
        // <c>reasoning_effort</c> は OpenAI にだけ送る。ツールがあって未指定なら none（モデルによっては、ないと 400 になる）。
        if (provider.Kind == LlmProviderKind.OpenAi)
        {
            var effort = reasoningEffort ?? (tools is { Count: > 0 } ? "none" : null);
            if (effort is not null)
                body["reasoning_effort"] = effort;
        }

        var toolCalls = new SortedDictionary<int, ToolCallAccum>();
        bool Interpret(string line, StreamAccum accum)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
                return false;
            var data = line["data:".Length..].Trim();
            if (data.Length == 0)
                return false;
            if (data == "[DONE]")
            {
                accum.Completed = true;
                return true;
            }

            StreamChunk? chunk;
            try
            {
                chunk = JsonSerializer.Deserialize<StreamChunk>(data, JsonOpts);
            }
            catch (JsonException)
            {
                return false;
            }

            if (chunk?.Usage?.PromptTokens is int pt)
                accum.PromptTokens = pt;
            var choice = chunk?.Choices?.FirstOrDefault();
            if (choice?.FinishReason is { Length: > 0 } fr)
            {
                accum.FinishReason = fr;
                accum.Completed = true;
            }
            var delta = choice?.Delta;
            if (delta is null)
                return false;

            var reasoningDelta = delta.Reasoning ?? delta.ReasoningContent;
            if (!string.IsNullOrEmpty(reasoningDelta))
            {
                accum.Reasoning.Append(reasoningDelta);
                onDelta?.Invoke(LlmDelta.Reasoning(reasoningDelta));
                ThrowIfDegenerated(provider, accum);
            }
            if (!string.IsNullOrEmpty(delta.Content))
            {
                accum.Content.Append(delta.Content);
                onDelta?.Invoke(LlmDelta.Content(delta.Content));
                ThrowIfDegenerated(provider, accum);
            }
            if (delta.ToolCalls is { Count: > 0 })
            {
                foreach (var tc in delta.ToolCalls)
                {
                    var idx = tc.Index ?? 0;
                    if (!toolCalls.TryGetValue(idx, out var acc))
                        toolCalls[idx] = acc = new ToolCallAccum();
                    if (!string.IsNullOrEmpty(tc.Id))
                        acc.Id = tc.Id;
                    if (!string.IsNullOrEmpty(tc.Function?.Name))
                        acc.Name = tc.Function!.Name;
                    if (!string.IsNullOrEmpty(tc.Function?.Arguments))
                        acc.Arguments.Append(tc.Function!.Arguments);
                    onDelta?.Invoke(LlmDelta.ToolCall(tc.Function?.Arguments ?? tc.Function?.Name ?? ""));
                }
                accum.HasToolCalls = toolCalls.Count > 0;
            }
            return false;
        }
        List<LlmToolCall> BuildCalls() => toolCalls.Values
            .Where(a => a.Name is { Length: > 0 })
            .Select(a => new LlmToolCall(a.Id ?? "", a.Name!, a.Arguments.Length > 0 ? a.Arguments.ToString() : "{}"))
            .ToList();

        var url = Combine(provider.BaseUrl, "chat/completions");
        try
        {
            var result = await PumpStreamAsync(provider, model, url, body, "[DONE]/finish_reason", Interpret, BuildCalls, ct);
            return toolChoiceApplied ? result with { ToolChoiceApplied = true } : result;
        }
        catch (LlmRequestException ex) when (
            provider.Kind == LlmProviderKind.OpenAi
            && ex.Kind == LlmFailureKind.HttpStatus
            && ex.Message.Contains("reasoning_effort", StringComparison.Ordinal))
        {
            // モデルの世代で受け付ける値が違うので、400 が reasoning_effort を指せば、付け外しして 1 回だけやり直す。
            if (!body.Remove("reasoning_effort"))
                body["reasoning_effort"] = "none";
            var result = await PumpStreamAsync(provider, model, url, body, "[DONE]/finish_reason", Interpret, BuildCalls, ct);
            return toolChoiceApplied ? result with { ToolChoiceApplied = true } : result;
        }
    }

    private async Task<LlmChatResult> ChatStreamOllamaAsync(
        LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolSpec>? tools, string? keepAlive, string? reasoningEffort, Action<LlmDelta>? onDelta, object? jsonSchema, CancellationToken ct,
        int? maxTokens = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["messages"] = messages.Select(MapOllamaMessage).ToArray(),
            ["stream"] = true,
        };
        if (maxTokens is int mt)
            body["options"] = new { num_predict = mt };
        if (tools is { Count: > 0 })
        {
            body["tools"] = tools.Select(t => new
            {
                type = "function",
                function = new { name = t.Name, description = t.Description, parameters = t.ParametersSchema },
            }).ToArray();
        }
        if (keepAlive is not null)
            body["keep_alive"] = keepAlive;
        if (reasoningEffort is not null)
            body["think"] = reasoningEffort == "none" ? false : reasoningEffort;
        if (jsonSchema is not null)
            body["format"] = jsonSchema;

        var calls = new List<LlmToolCall>();
        bool Interpret(string line, StreamAccum accum)
        {
            if (line.Length == 0)
                return false;

            OllamaStreamChunk? chunk;
            try
            {
                chunk = JsonSerializer.Deserialize<OllamaStreamChunk>(line, JsonOpts);
            }
            catch (JsonException)
            {
                return false;
            }
            if (chunk is null)
                return false;

            var msg = chunk.Message;
            if (msg is not null)
            {
                if (!string.IsNullOrEmpty(msg.Thinking))
                {
                    accum.Reasoning.Append(msg.Thinking);
                    onDelta?.Invoke(LlmDelta.Reasoning(msg.Thinking));
                    ThrowIfDegenerated(provider, accum);
                }
                if (!string.IsNullOrEmpty(msg.Content))
                {
                    accum.Content.Append(msg.Content);
                    onDelta?.Invoke(LlmDelta.Content(msg.Content));
                    ThrowIfDegenerated(provider, accum);
                }
                if (msg.ToolCalls is { Count: > 0 })
                {
                    foreach (var tc in msg.ToolCalls)
                        if (tc.Function?.Name is { Length: > 0 } name)
                        {
                            calls.Add(new LlmToolCall($"call_{calls.Count}", name, ArgsRaw(tc.Function.Arguments)));
                            onDelta?.Invoke(LlmDelta.ToolCall(name));
                        }
                    accum.HasToolCalls = calls.Count > 0;
                }
            }

            if (chunk.PromptEvalCount is int pec)
                accum.PromptTokens = pec;
            if (chunk.Done)
            {
                accum.Completed = true;
                accum.FinishReason = chunk.DoneReason;
                accum.ServerStats = new OllamaServerStats(
                    chunk.LoadDuration, chunk.PromptEvalCount, chunk.PromptEvalDuration,
                    chunk.EvalCount, chunk.EvalDuration, chunk.TotalDuration);
                return true;
            }
            return false;
        }

        return await PumpStreamAsync(provider, model, OllamaChatUrl(provider.BaseUrl), body, "done", Interpret, () => calls, ct);
    }

    private sealed class StreamAccum
    {
        public StringBuilder Content { get; } = new();
        public StringBuilder Reasoning { get; } = new();
        public string? FinishReason;
        public bool Completed;
        public bool HasToolCalls;
        public int? PromptTokens;
        public OllamaServerStats? ServerStats;
        public int NextDegenerationCheckAt = 256;
    }

    /// <summary>反復やトークン片の漏れを検出したら打ち切る。force は完了時の検査。</summary>
    private static void ThrowIfDegenerated(LlmProviderConfig provider, StreamAccum accum, bool force = false)
    {
        var len = accum.Content.Length + accum.Reasoning.Length;
        if (!force && len < accum.NextDegenerationCheckAt)
            return;
        accum.NextDegenerationCheckAt = len + 256;

        var contentTail = accum.Content.ToString(Math.Max(0, accum.Content.Length - 2048), Math.Min(2048, accum.Content.Length));
        var reasoningTail = accum.Reasoning.ToString(Math.Max(0, accum.Reasoning.Length - 2048), Math.Min(2048, accum.Reasoning.Length));
        if (DegenerationDetector.IsDegenerate(contentTail) || DegenerationDetector.IsDegenerate(reasoningTail))
            throw new LlmRequestException($"{provider.Name}: 生成が縮退（同一断片の反復またはテンプレトークン漏出）したため打ち切りました。", LlmFailureKind.Degenerated);
    }

    /// <summary>要求を送り、行を読みながら打ち切り・エラーの分類・完了の確認をする共通の処理。</summary>
    private async Task<LlmChatResult> PumpStreamAsync(
        LlmProviderConfig provider, string model, Uri url, Dictionary<string, object?> body, string doneSignal,
        Func<string, StreamAccum, bool> interpret, Func<List<LlmToolCall>> buildCalls, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body, options: JsonOpts),
        };
        ApplyAuth(req, provider);

        // 最初のトークンまでの上限は送信時に 1 回だけ設定する（keep-alive で延びないように）。そのあとは受信のたびに延ばす。
        using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        void Bump(bool produced)
        {
            if (produced)
                idleCts.CancelAfter(_options.IdleTimeout);
        }
        // 応答ヘッダのあとの時間切れは Timeout、ヘッダも来なければ Idle。
        LlmRequestException Idle(bool produced, LlmFailureKind kind = LlmFailureKind.Timeout) => produced
            ? new($"{provider.Name}: 応答が {_options.IdleTimeout.TotalSeconds:0} 秒間ありませんでした（無反応として打ち切り）。", kind)
            : new($"{provider.Name}: 最初の応答が {_options.FirstTokenTimeout.TotalSeconds:0} 秒間ありませんでした（プリフィル/ロードの上限超過として打ち切り）。", kind);

        var client = httpFactory.CreateClient(LlmClientOptions.HttpClientName);
        idleCts.CancelAfter(_options.FirstTokenTimeout);
        HttpResponseMessage res;
        try
        {
            res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, idleCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw Idle(produced: false, LlmFailureKind.Idle);
        }
        using (res)
        {
            if (!res.IsSuccessStatusCode)
            {
                var detail = await SafeReadAsync(res, idleCts.Token);
                throw new LlmRequestException($"{provider.Name}: HTTP {(int)res.StatusCode} {res.ReasonPhrase}. {detail}", LlmErrorClassification.ClassifyErrorBody(detail));
            }

            await using var stream = await res.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream);

            var accum = new StreamAccum();
            var firstTokenReported = false;
            var truncated = false;
            Stopwatch? thinkClock = null;

            IDisposable? healthSub = null;
            ChannelReader<ProbeObservation>? healthReader = null;
            if (provider.Kind == LlmProviderKind.Ollama && health is not null)
                healthSub = health.Subscribe(provider.Name, out healthReader);
            var watchState = new FirstTokenWatchState();

            try
            {
                while (true)
                {
                    var produced = accum.Content.Length > 0 || accum.Reasoning.Length > 0 || accum.HasToolCalls;
                    Bump(produced);

                    if (produced && !firstTokenReported)
                    {
                        firstTokenReported = true;
                        health?.ReportFirstToken(provider.Name);
                    }

                    if (produced && healthReader is not null)
                    {
                        healthSub!.Dispose();
                        healthSub = null;
                        healthReader = null;
                    }

                    string? line;
                    try
                    {
                        if (healthReader is not null)
                        {
                            var lineTask = reader.ReadLineAsync(idleCts.Token).AsTask();
                            while (true)
                            {
                                var obsTask = healthReader.WaitToReadAsync(idleCts.Token).AsTask();
                                var completed = await Task.WhenAny(lineTask, obsTask);
                                if (completed == lineTask)
                                {
                                    line = await lineTask;
                                    break;
                                }
                                if (!await obsTask || !healthReader.TryRead(out var obs))
                                    continue;

                                var verdict = FirstTokenWatch.Evaluate(obs, model, ref watchState);
                                if (verdict == FirstTokenVerdict.AbortServerDown)
                                    throw new LlmRequestException($"{provider.Name}: ヘルスプローブがサーバ停止を連続検知したため打ち切りました。", LlmFailureKind.Idle);
                                if (verdict == FirstTokenVerdict.AbortRequestLost)
                                    throw new LlmRequestException($"{provider.Name}: サーバは応答するがリクエストが処理されていません（ps に対象モデルが現れません）。", LlmFailureKind.Stalled);
                            }
                        }
                        else
                        {
                            line = await reader.ReadLineAsync(idleCts.Token);
                        }
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw Idle(produced);
                    }
                    if (line is null)
                        break;

                    var producedLen = accum.Reasoning.Length + accum.Content.Length;
                    if (interpret(line, accum))
                        break;

                    // 本文も思考も増えない行は、監視の時間に含めない。
                    if (accum.Reasoning.Length + accum.Content.Length == producedLen)
                        continue;

                    if (!accum.HasToolCalls && !HasAnswerContent(accum.Content) && ThinkingSpiralled(accum.Reasoning, accum.Content, ref thinkClock))
                    {
                        truncated = true;
                        break;
                    }
                }
            }
            finally
            {
                healthSub?.Dispose();
            }

            // 完了の合図が無く切れたら失敗にする。
            if (!accum.Completed && !truncated)
                throw new LlmRequestException($"{provider.Name}: 応答ストリームが完了 signal（{doneSignal}）なしで切断されました（生成失敗として扱う）。");

            // 短い応答は間引きの検査を通らないので、完了時に必ず検査する。
            ThrowIfDegenerated(provider, accum, force: true);

            return new LlmChatResult(
                accum.Content.Length > 0 ? accum.Content.ToString() : null, buildCalls(), accum.FinishReason,
                accum.Reasoning.Length > 0 ? accum.Reasoning.ToString() : null, truncated, accum.PromptTokens, accum.ServerStats);
        }
    }

    private static Uri OllamaChatUrl(string baseUrl) => OllamaNativeUrl(baseUrl, "chat");

    private static Uri OllamaNativeUrl(string baseUrl, string path)
    {
        var b = baseUrl.TrimEnd('/');
        if (b.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            b = b[..^3].TrimEnd('/');
        return new Uri($"{b}/api/{path}");
    }

    /// <summary>
    /// Ollama のモデル名が同じモデルを指すか。大文字と小文字を区別せず、タグの無い名前は <c>:latest</c> として比べる
    /// （Ollama は、タグを省いた名前を <c>:latest</c> として扱い、一覧にはタグ付きで返す）。
    /// </summary>
    internal static bool SameOllamaModel(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            return false;
        return string.Equals(WithTag(a), WithTag(b), StringComparison.OrdinalIgnoreCase);

        static string WithTag(string name) => name.IndexOf(':', name.LastIndexOf('/') + 1) >= 0 ? name : name + ":latest";
    }

    /// <summary>Ollama の実効のコンテキスト長。<c>/api/ps</c> の値、次に <c>/api/show</c> の <c>num_ctx</c>。学習時の最大長は使わない（実行時の長さと違うため）。</summary>
    public async Task<int?> GetModelContextTokensAsync(LlmProviderConfig provider, string model, CancellationToken ct = default)
    {
        if (provider.Kind != LlmProviderKind.Ollama)
            return null;
        try
        {
            using (var psReq = new HttpRequestMessage(HttpMethod.Get, OllamaNativeUrl(provider.BaseUrl, "ps")))
            {
                ApplyAuth(psReq, provider);
                using var psClient = httpFactory.CreateClient();
                using var psRes = await psClient.SendAsync(psReq, ct);
                if (psRes.IsSuccessStatusCode)
                {
                    var psDoc = await psRes.Content.ReadFromJsonAsync<JsonElement>(JsonOpts, ct);
                    if (psDoc.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array)
                    {
                        // ロード済みが 1 件でも、名前が違えば別のモデルとして扱う（未ロードのモデルに、
                        // ロード済みの別のモデルの長さを返さない）。名前の書き方の違いは、タグの補完で吸収する。
                        JsonElement? match = null;
                        foreach (var m in models.EnumerateArray())
                        {
                            var name = m.TryGetProperty("name", out var n) ? n.GetString() : null;
                            var mid = m.TryGetProperty("model", out var mo) ? mo.GetString() : null;
                            if (SameOllamaModel(name, model) || SameOllamaModel(mid, model))
                                match = m;
                        }
                        if (match is { } t && t.TryGetProperty("context_length", out var cl)
                            && cl.ValueKind == JsonValueKind.Number && cl.TryGetInt32(out var live) && live > 0)
                            return live;
                    }
                }
            }
            using var showReq = new HttpRequestMessage(HttpMethod.Post, OllamaNativeUrl(provider.BaseUrl, "show"))
            {
                Content = JsonContent.Create(new { model }, options: JsonOpts),
            };
            ApplyAuth(showReq, provider);
            using var showClient = httpFactory.CreateClient();
            using var showRes = await showClient.SendAsync(showReq, ct);
            if (showRes.IsSuccessStatusCode)
            {
                var doc = await showRes.Content.ReadFromJsonAsync<JsonElement>(JsonOpts, ct);
                if (doc.TryGetProperty("parameters", out var p) && p.ValueKind == JsonValueKind.String)
                {
                    foreach (var line in (p.GetString() ?? "").Split('\n'))
                    {
                        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 2 && parts[0] == "num_ctx" && int.TryParse(parts[1], out var nc) && nc > 0)
                            return nc;
                    }
                }
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary><c>/api/chat</c> の形にする。思考は送らない（欄の名前を公式の資料で確認できていない）。</summary>
    private static object MapOllamaMessage(LlmChatMessage m)
    {
        var msg = new Dictionary<string, object?> { ["role"] = m.Role, ["content"] = m.Content ?? "" };
        if (m.Role == "tool" && m.ToolName is { Length: > 0 })
            msg["tool_name"] = m.ToolName;
        if (m.ImageDataUrls is { Count: > 0 })
            msg["images"] = m.ImageDataUrls.Select(StripDataUrl).ToArray();
        if (m.ToolCalls is { Count: > 0 })
            msg["tool_calls"] = m.ToolCalls.Select(tc => new
            {
                function = new { name = tc.Name, arguments = ParseArgsNode(tc.ArgumentsJson) },
            }).ToArray();
        return msg;
    }

    private static string StripDataUrl(string s)
    {
        if (s.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = s.IndexOf(',');
            if (comma >= 0)
                return s[(comma + 1)..];
        }
        return s;
    }

    private static System.Text.Json.Nodes.JsonNode ParseArgsNode(string? json)
    {
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                if (System.Text.Json.Nodes.JsonNode.Parse(json) is System.Text.Json.Nodes.JsonObject o)
                    return o;
            }
            catch (JsonException)
            {
            }
        }
        return new System.Text.Json.Nodes.JsonObject();
    }

    private static string ArgsRaw(JsonElement args) =>
        args.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? args.GetRawText() : "{}";

    private bool ThinkingSpiralled(StringBuilder reasoning, StringBuilder content, ref Stopwatch? clock)
    {
        clock ??= Stopwatch.StartNew();
        return ThinkingWatchdog.Spiralled(
            reasoning.Length + content.Length, clock.Elapsed, _options.ThinkingCharBudget, _options.ThinkingBudget);
    }

    private static bool HasAnswerContent(StringBuilder content)
    {
        var s = content.ToString();
        var close = s.LastIndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        if (close >= 0)
            return s.AsSpan(close + "</think>".Length).Trim().Length > 0;
        if (s.Contains("<think", StringComparison.OrdinalIgnoreCase))
            return false;
        return s.Trim().Length > 0;
    }

    private sealed class ToolCallAccum
    {
        public string? Id;
        public string? Name;
        public StringBuilder Arguments { get; } = new();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Combine(provider.BaseUrl, "models"));
        ApplyAuth(req, provider);

        using var client = httpFactory.CreateClient();
        using var res = await client.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var detail = await SafeReadAsync(res, ct);
            throw new LlmRequestException($"{provider.Name}: HTTP {(int)res.StatusCode} {res.ReasonPhrase}. {detail}", LlmFailureKind.HttpStatus);
        }

        var parsed = await res.Content.ReadFromJsonAsync<ModelsResponse>(JsonOpts, ct);
        return parsed?.Data?.Select(d => d.Id).Where(id => !string.IsNullOrEmpty(id)).ToList() ?? [];
    }

    private static object MapMessage(LlmChatMessage m, bool allowReasoning)
    {
        if (m.Role == "tool")
            return new { role = "tool", tool_call_id = m.ToolCallId, content = m.Content ?? "" };
        if (m.ImageDataUrls is { Count: > 0 })
        {
            var parts = new List<object>();
            if (!string.IsNullOrEmpty(m.Content))
                parts.Add(new { type = "text", text = m.Content });
            foreach (var url in m.ImageDataUrls)
                parts.Add(new { type = "image_url", image_url = new { url } });
            return new { role = m.Role, content = parts };
        }
        if (m.ToolCalls is { Count: > 0 })
        {
            var call = new Dictionary<string, object?>
            {
                ["role"] = m.Role,
                ["content"] = m.Content,
                ["tool_calls"] = m.ToolCalls.Select(tc => new
                {
                    id = tc.Id,
                    type = "function",
                    function = new { name = tc.Name, arguments = tc.ArgumentsJson },
                }).ToArray(),
            };
            AddReasoning(call, m, allowReasoning);
            return call;
        }
        var plain = new Dictionary<string, object?> { ["role"] = m.Role, ["content"] = m.Content ?? "" };
        AddReasoning(plain, m, allowReasoning);
        return plain;
    }

    private static void AddReasoning(Dictionary<string, object?> msg, LlmChatMessage m, bool allow)
    {
        if (allow && !string.IsNullOrWhiteSpace(m.Reasoning))
            msg["reasoning_content"] = m.Reasoning;
    }

    private static void ApplyAuth(HttpRequestMessage req, LlmProviderConfig provider)
    {
        if (!string.IsNullOrEmpty(provider.ApiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", provider.ApiKey);
    }

    private static Uri Combine(string baseUrl, string path) => new($"{baseUrl.TrimEnd('/')}/{path}");

    private static async Task<string> SafeReadAsync(HttpResponseMessage res, CancellationToken ct)
    {
        try
        {
            var s = await res.Content.ReadAsStringAsync(ct);
            return s.Length > 500 ? s[..500] : s;
        }
        catch
        {
            return "";
        }
    }

    private sealed record ChatResponse([property: JsonPropertyName("choices")] List<Choice>? Choices);
    private sealed record Choice(
        [property: JsonPropertyName("message")] ChoiceMessage? Message,
        [property: JsonPropertyName("finish_reason")] string? FinishReason);
    private sealed record ChoiceMessage(
        [property: JsonPropertyName("content")] string? Content,
        [property: JsonPropertyName("tool_calls")] List<ToolCallDto>? ToolCalls);
    private sealed record ToolCallDto(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("function")] FunctionDto? Function);
    private sealed record FunctionDto(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("arguments")] string? Arguments);
    private sealed record ModelsResponse([property: JsonPropertyName("data")] List<ModelEntry>? Data);
    private sealed record ModelEntry([property: JsonPropertyName("id")] string Id);

    private sealed record StreamChunk(
        [property: JsonPropertyName("choices")] List<StreamChoice>? Choices,
        [property: JsonPropertyName("usage")] UsageDto? Usage = null);
    private sealed record UsageDto([property: JsonPropertyName("prompt_tokens")] int? PromptTokens);
    private sealed record StreamChoice(
        [property: JsonPropertyName("delta")] StreamDelta? Delta,
        [property: JsonPropertyName("finish_reason")] string? FinishReason);
    private sealed record StreamDelta(
        [property: JsonPropertyName("content")] string? Content,
        [property: JsonPropertyName("reasoning")] string? Reasoning,
        [property: JsonPropertyName("reasoning_content")] string? ReasoningContent,
        [property: JsonPropertyName("tool_calls")] List<StreamToolCall>? ToolCalls);
    private sealed record StreamToolCall(
        [property: JsonPropertyName("index")] int? Index,
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("function")] FunctionDto? Function);

    private sealed record OllamaStreamChunk(
        [property: JsonPropertyName("message")] OllamaMessageDto? Message,
        [property: JsonPropertyName("done")] bool Done,
        [property: JsonPropertyName("done_reason")] string? DoneReason,
        [property: JsonPropertyName("prompt_eval_count")] int? PromptEvalCount = null,
        [property: JsonPropertyName("load_duration")] long? LoadDuration = null,
        [property: JsonPropertyName("prompt_eval_duration")] long? PromptEvalDuration = null,
        [property: JsonPropertyName("eval_count")] int? EvalCount = null,
        [property: JsonPropertyName("eval_duration")] long? EvalDuration = null,
        [property: JsonPropertyName("total_duration")] long? TotalDuration = null);
    private sealed record OllamaMessageDto(
        [property: JsonPropertyName("content")] string? Content,
        [property: JsonPropertyName("thinking")] string? Thinking,
        [property: JsonPropertyName("tool_calls")] List<OllamaToolCallDto>? ToolCalls);
    private sealed record OllamaToolCallDto(
        [property: JsonPropertyName("function")] OllamaFunctionDto? Function);
    private sealed record OllamaFunctionDto(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("arguments")] JsonElement Arguments);
}

/// <summary>失敗の種類。</summary>
public enum LlmFailureKind
{
    /// <summary>接続できないなど、機械が眠っている可能性がある。</summary>
    Idle,

    /// <summary>HTTP のエラー。到達はできている。</summary>
    HttpStatus,

    /// <summary>コンテキストに収まらない。文脈を縮めて再試行する。</summary>
    ContextOverflow,

    /// <summary>応答が途中で切れるなどの不整合。</summary>
    Protocol,

    /// <summary>生成が縮退した。</summary>
    Degenerated,

    /// <summary>サーバは応答するが、要求が処理された形跡が無い。</summary>
    Stalled,

    /// <summary>応答ヘッダのあとで、待ち切れずに打ち切った。WOL の対象にせず、Red にもしない。</summary>
    Timeout,

    /// <summary>送信のあとで Runner の接続が落ちた。到達性の失敗として扱い、同じ Runner へ 1 回だけ投げ直す。</summary>
    Disconnected,
}

/// <summary>LLM の呼び出しの失敗。</summary>
public sealed class LlmRequestException(string message, LlmFailureKind kind = LlmFailureKind.Protocol, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>失敗の種類。</summary>
    public LlmFailureKind Kind { get; } = kind;

    /// <summary>要求が相手に届いてから失敗したか。</summary>
    public bool Dispatched { get; init; }

    /// <summary>失敗の前に出力を途中まで流したか。</summary>
    public bool StreamedOutput { get; init; }
}
