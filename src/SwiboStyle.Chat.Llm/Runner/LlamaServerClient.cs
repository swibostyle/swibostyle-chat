using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Runner;

/// <summary>
/// 同じ機械の llama-server を呼ぶクライアント。
/// 自前のタイムアウトは持たず、CancellationToken に従う。思考の打ち切りと縮退の検出はここでも行う。
/// </summary>
public sealed class LlamaServerClient(HttpClient http, Uri baseUrl, LlmClientOptions? options = null)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    private readonly LlmClientOptions _options = options ?? new LlmClientOptions();

    /// <summary>Runner 自身が書く body の鍵。<see cref="Runner.RunnerChatRequest.Extras"/> に同じ鍵があっても載せない。</summary>
    public static readonly IReadOnlySet<string> ReservedBodyKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "model", "messages", "stream", "id_slot", "cache_prompt", "return_progress",
        "tools", "tool_choice", "max_tokens", "reasoning_effort", "thinking_budget_tokens",
    };

    /// <summary>ファイルに触れうる名前の引数は載せない。自分の設定の取り違えを防ぐためのもので、安全の境界ではない。</summary>
    public static bool LooksLikeFilesystemKey(string key) =>
        key.Contains("path", StringComparison.OrdinalIgnoreCase)
        || key.Contains("file", StringComparison.OrdinalIgnoreCase)
        || key.Contains("dir", StringComparison.OrdinalIgnoreCase);

    /// <summary>1 回のチャットを実行する。onActivity はサーバから何か届くたびに呼ぶ（プリフィルの進捗を含む）。</summary>
    public async Task<LlmChatResult> ChatStreamAsync(
        string model, IReadOnlyList<LlmChatMessage> messages, IReadOnlyList<LlmToolSpec>? tools,
        string? reasoningEffort, int idSlot, Action<LlmDelta>? onDelta, CancellationToken ct, int? maxTokens = null,
        Action? onActivity = null, int? thinkingBudgetTokens = null, string? toolChoice = null,
        IReadOnlyDictionary<string, JsonElement>? extras = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["messages"] = messages.Select(MapMessage).ToArray(),
            ["stream"] = true,
            ["id_slot"] = idSlot,
            ["cache_prompt"] = true,
            // プリフィルの進捗を流してもらう。無いと、長いプリフィルが無反応と扱われる。
            ["return_progress"] = true,
        };
        if (maxTokens is int mt)
            body["max_tokens"] = mt;
        if (thinkingBudgetTokens is int tb)
            body["thinking_budget_tokens"] = tb;
        if (tools is { Count: > 0 })
        {
            body["tools"] = tools.Select(t => new
            {
                type = "function",
                function = new { name = t.Name, description = t.Description, parameters = t.ParametersSchema },
            }).ToArray();
        }
        if (reasoningEffort is not null)
            body["reasoning_effort"] = reasoningEffort;
        var toolChoiceApplied = false;
        if (toolChoice is not null && tools is { Count: > 0 })
        {
            body["tool_choice"] = toolChoice;
            toolChoiceApplied = true;
        }

        // Extras はそのまま body に載せる。ただし Runner が書く鍵と、ファイルに触れうる名前は載せず、結果に残す。
        var extrasApplied = new List<string>();
        var extrasRefused = new List<string>();
        foreach (var (key, value) in extras ?? new Dictionary<string, JsonElement>())
        {
            if (string.IsNullOrWhiteSpace(key) || ReservedBodyKeys.Contains(key) || LooksLikeFilesystemKey(key))
            {
                extrasRefused.Add(key);
                continue;
            }
            body[key] = value;
            extrasApplied.Add(key);
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, Combine("v1/chat/completions"))
        {
            Content = JsonContent.Create(body, options: JsonOpts),
        };
        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!res.IsSuccessStatusCode)
        {
            var detail = await SafeReadAsync(res, ct);
            throw new LlmRequestException($"llama-server: HTTP {(int)res.StatusCode} {res.ReasonPhrase}. {detail}", LlmFailureKind.HttpStatus);
        }

        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        var content = new StringBuilder();
        var reasoning = new StringBuilder();
        var toolCalls = new SortedDictionary<int, ToolCallAccum>();
        string? finishReason = null;
        var completed = false;
        var truncated = false;
        var hasToolCalls = false;
        int? usagePromptTokens = null;
        TimingsDto? latestTimings = null;
        var nextDegenerationCheckAt = 256;
        Stopwatch? thinkClock = null;

        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null)
                break;

            if (!line.StartsWith("data:", StringComparison.Ordinal))
                continue;
            var data = line["data:".Length..].Trim();
            if (data.Length == 0)
                continue;
            if (data == "[DONE]")
            {
                completed = true;
                break;
            }

            StreamChunk? chunk;
            try
            {
                chunk = JsonSerializer.Deserialize<StreamChunk>(data, JsonOpts);
            }
            catch (JsonException)
            {
                continue;
            }
            if (chunk is null)
                continue;

            // 何か届くたびに呼ぶ。
            onActivity?.Invoke();

            if (chunk.Usage?.PromptTokens is int pt)
                usagePromptTokens = pt;
            if (chunk.Timings is not null)
                latestTimings = chunk.Timings;

            var choice = chunk.Choices?.FirstOrDefault();
            if (choice?.FinishReason is { Length: > 0 } fr)
                finishReason = fr;
            var delta = choice?.Delta;
            if (delta is null)
                continue;

            var producedBefore = content.Length + reasoning.Length;

            if (!string.IsNullOrEmpty(delta.Content))
            {
                content.Append(delta.Content);
                onDelta?.Invoke(LlmDelta.Content(delta.Content));
            }
            if (!string.IsNullOrEmpty(delta.ReasoningContent))
            {
                reasoning.Append(delta.ReasoningContent);
                onDelta?.Invoke(LlmDelta.Reasoning(delta.ReasoningContent));
            }

            if (delta.ToolCalls is { Count: > 0 })
            {
                hasToolCalls = true;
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
            }

            if (content.Length + reasoning.Length == producedBefore)
                continue;

            ThrowIfDegenerated(content, reasoning, ref nextDegenerationCheckAt);

            if (!hasToolCalls && !HasAnswerContent(content) && ThinkingSpiralled(reasoning, content, ref thinkClock))
            {
                truncated = true;
                break;
            }
        }

        // 完了の合図が無く切れたら失敗にする。打ち切った場合は除く。
        if (!completed && !truncated)
            throw new LlmRequestException("llama-server: 応答ストリームが完了 signal（[DONE]）なしで切断されました（生成失敗として扱う）。");

        ThrowIfDegenerated(content, reasoning, ref nextDegenerationCheckAt, force: true);

        var calls = toolCalls.Values
            .Where(a => a.Name is { Length: > 0 })
            .Select(a => new LlmToolCall(a.Id ?? "", a.Name!, a.Arguments.Length > 0 ? a.Arguments.ToString() : "{}"))
            .ToList();

        // llama-server の prompt_n はキャッシュに当たった分を含まないので、usage が無ければ足して全長にする。
        int? promptTokens = usagePromptTokens
            ?? (latestTimings?.PromptN is int pn ? pn + (latestTimings.CacheN ?? 0) : null);

        OllamaServerStats? serverStats = latestTimings is null ? null : new OllamaServerStats(
            LoadDurationNs: null,
            PromptEvalCount: latestTimings.PromptN,
            PromptEvalDurationNs: latestTimings.PromptMs is double pms ? (long)(pms * 1_000_000) : null,
            EvalCount: latestTimings.PredictedN,
            EvalDurationNs: latestTimings.PredictedMs is double dms ? (long)(dms * 1_000_000) : null,
            TotalDurationNs: null);

        return new LlmChatResult(
            content.Length > 0 ? content.ToString() : null, calls, finishReason,
            reasoning.Length > 0 ? reasoning.ToString() : null, ThinkingTruncated: truncated, promptTokens, serverStats,
            ToolChoiceApplied: toolChoiceApplied,
            ExtrasApplied: extrasApplied,
            ExtrasRefused: extrasRefused);
    }

    /// <summary>思考が暴走しているか。</summary>
    private bool ThinkingSpiralled(StringBuilder reasoning, StringBuilder content, ref Stopwatch? clock)
    {
        clock ??= Stopwatch.StartNew();
        return ThinkingWatchdog.Spiralled(
            reasoning.Length + content.Length, clock.Elapsed, _options.ThinkingCharBudget, _options.ThinkingBudget);
    }

    /// <summary>答えが出始めたか。思考は別の欄で届くので、content が空でなければよい。</summary>
    private static bool HasAnswerContent(StringBuilder content)
    {
        for (var i = 0; i < content.Length; i++)
        {
            if (!char.IsWhiteSpace(content[i]))
                return true;
        }
        return false;
    }

    private static void ThrowIfDegenerated(StringBuilder content, StringBuilder reasoning, ref int nextCheckAt, bool force = false)
    {
        var len = content.Length + reasoning.Length;
        if (!force && len < nextCheckAt)
            return;
        nextCheckAt = len + 256;

        var contentTail = content.ToString(Math.Max(0, content.Length - 2048), Math.Min(2048, content.Length));
        var reasoningTail = reasoning.ToString(Math.Max(0, reasoning.Length - 2048), Math.Min(2048, reasoning.Length));
        if (DegenerationDetector.IsDegenerate(contentTail) || DegenerationDetector.IsDegenerate(reasoningTail))
        {
            throw new LlmRequestException(
                "llama-server: 生成が縮退（同一断片の反復またはテンプレトークン漏出）したため打ち切りました。", LlmFailureKind.Degenerated);
        }
    }

    /// <summary>501 は起動の設定の誤りでも返るので、本文も確かめる。</summary>
    private static void ThrowIfSlotHasMedia(HttpResponseMessage res, string detail, string operation)
    {
        if (res.StatusCode != System.Net.HttpStatusCode.NotImplemented)
            return;
        if (!detail.Contains("image/audio", StringComparison.OrdinalIgnoreCase))
            return;
        throw new LlamaSlotHasMediaException(
            $"llama-server: スロットが画像/音声トークンを保持しているため {operation} できません（HTTP 501）。{MediaLegacyHint} {detail}");
    }

    /// <summary>古い llama-server 向けの説明。</summary>
    private const string MediaLegacyHint = "b10398 以降の llama-server では解消しています（上流 #26640・save も erase も）＝お使いのサーバが旧版の可能性があります。";

    /// <summary>スロットの KV キャッシュをファイルに保存する。</summary>
    public async Task<LlamaSlotSaveResult> SaveSlotAsync(int slotId, string filename, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, Combine($"slots/{slotId}?action=save"))
        {
            Content = JsonContent.Create(new { filename }, options: JsonOpts),
        };
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var detail = await SafeReadAsync(res, ct);
            ThrowIfSlotHasMedia(res, detail, "退避");
            throw new LlmRequestException($"llama-server: HTTP {(int)res.StatusCode} {res.ReasonPhrase}. {detail}", LlmFailureKind.HttpStatus);
        }

        var doc = await TryReadJsonAsync(res, ct);
        return new LlamaSlotSaveResult(TryGetInt(doc, "n_saved"), TryGetLong(doc, "n_written"), TryGetDouble(doc, "save_ms"));
    }

    /// <summary>スロットの KV キャッシュをファイルから戻す。</summary>
    public async Task<LlamaSlotRestoreResult> RestoreSlotAsync(int slotId, string filename, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, Combine($"slots/{slotId}?action=restore"))
        {
            Content = JsonContent.Create(new { filename }, options: JsonOpts),
        };
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var detail = await SafeReadAsync(res, ct);
            throw new LlmRequestException($"llama-server: HTTP {(int)res.StatusCode} {res.ReasonPhrase}. {detail}", LlmFailureKind.HttpStatus);
        }

        var doc = await TryReadJsonAsync(res, ct);
        var nRestored = TryGetInt(doc, "n_restored") ?? TryGetInt(doc, "n_read");
        return new LlamaSlotRestoreResult(nRestored, TryGetDouble(doc, "restore_ms"));
    }

    /// <summary>スロットの KV キャッシュを消す。</summary>
    public async Task EraseSlotAsync(int slotId, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, Combine($"slots/{slotId}?action=erase"));
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var detail = await SafeReadAsync(res, ct);
            ThrowIfSlotHasMedia(res, detail, "消去");
            throw new LlmRequestException($"llama-server: HTTP {(int)res.StatusCode} {res.ReasonPhrase}. {detail}", LlmFailureKind.HttpStatus);
        }
    }

    /// <summary>スロットの一覧。</summary>
    public async Task<IReadOnlyList<LlamaSlotInfo>> GetSlotsAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Combine("slots"));
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var detail = await SafeReadAsync(res, ct);
            throw new LlmRequestException($"llama-server: HTTP {(int)res.StatusCode} {res.ReasonPhrase}. {detail}", LlmFailureKind.HttpStatus);
        }

        var slots = await res.Content.ReadFromJsonAsync<List<SlotDto>>(JsonOpts, ct) ?? [];
        return slots.Select(s => new LlamaSlotInfo(s.Id, s.Prompt, s.IdTask)).ToList();
    }

    /// <summary>ヘルスの確認。失敗は false。</summary>
    public async Task<bool> IsHealthyAsync(CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, Combine("health"));
            using var res = await http.SendAsync(req, ct);
            return res.IsSuccessStatusCode;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private Uri Combine(string pathAndQuery) => new($"{baseUrl.ToString().TrimEnd('/')}/{pathAndQuery}");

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

    private static async Task<JsonElement> TryReadJsonAsync(HttpResponseMessage res, CancellationToken ct)
    {
        try
        {
            return await res.Content.ReadFromJsonAsync<JsonElement>(JsonOpts, ct);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static int? TryGetInt(JsonElement doc, string name) =>
        doc.ValueKind == JsonValueKind.Object && doc.TryGetProperty(name, out var v)
            && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static long? TryGetLong(JsonElement doc, string name) =>
        doc.ValueKind == JsonValueKind.Object && doc.TryGetProperty(name, out var v)
            && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l) ? l : null;

    private static double? TryGetDouble(JsonElement doc, string name) =>
        doc.ValueKind == JsonValueKind.Object && doc.TryGetProperty(name, out var v)
            && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static object MapMessage(LlmChatMessage m)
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
            AddReasoning(call, m);
            return call;
        }
        var plain = new Dictionary<string, object?> { ["role"] = m.Role, ["content"] = m.Content ?? "" };
        AddReasoning(plain, m);
        return plain;
    }

    private static void AddReasoning(Dictionary<string, object?> msg, LlmChatMessage m)
    {
        if (!string.IsNullOrWhiteSpace(m.Reasoning))
            msg["reasoning_content"] = m.Reasoning;
    }

    private sealed class ToolCallAccum
    {
        public string? Id;
        public string? Name;
        public StringBuilder Arguments { get; } = new();
    }

    private sealed record StreamChunk(
        [property: JsonPropertyName("choices")] List<StreamChoice>? Choices,
        [property: JsonPropertyName("timings")] TimingsDto? Timings = null,
        [property: JsonPropertyName("usage")] UsageDto? Usage = null);
    private sealed record StreamChoice(
        [property: JsonPropertyName("delta")] StreamDelta? Delta,
        [property: JsonPropertyName("finish_reason")] string? FinishReason);
    private sealed record StreamDelta(
        [property: JsonPropertyName("content")] string? Content,
        [property: JsonPropertyName("reasoning_content")] string? ReasoningContent,
        [property: JsonPropertyName("tool_calls")] List<StreamToolCall>? ToolCalls);
    private sealed record StreamToolCall(
        [property: JsonPropertyName("index")] int? Index,
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("function")] FunctionDto? Function);
    private sealed record FunctionDto(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("arguments")] string? Arguments);
    private sealed record TimingsDto(
        [property: JsonPropertyName("prompt_n")] int? PromptN,
        [property: JsonPropertyName("prompt_ms")] double? PromptMs,
        [property: JsonPropertyName("predicted_n")] int? PredictedN,
        [property: JsonPropertyName("predicted_ms")] double? PredictedMs,
        [property: JsonPropertyName("cache_n")] int? CacheN);
    private sealed record UsageDto([property: JsonPropertyName("prompt_tokens")] int? PromptTokens);
    private sealed record SlotDto(
        [property: JsonPropertyName("id")] int Id,
        [property: JsonPropertyName("prompt")] string? Prompt,
        [property: JsonPropertyName("id_task")] long? IdTask);
}

/// <summary>保存の結果。無い欄は null。</summary>
public sealed record LlamaSlotSaveResult(int? NSaved, long? NWritten, double? SaveMs);

/// <summary>復元の結果。</summary>
public sealed record LlamaSlotRestoreResult(int? NRestored, double? RestoreMs);

/// <summary>スロット 1 件。Prompt は llama-server のデバッグの設定があるときだけ入る。</summary>
public sealed record LlamaSlotInfo(int Id, string? Prompt, long? IdTask = null);
