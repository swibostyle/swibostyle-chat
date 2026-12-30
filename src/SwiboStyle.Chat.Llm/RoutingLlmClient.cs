using SwiboStyle.Chat.Llm.Runner;

namespace SwiboStyle.Chat.Llm;

/// <summary>プロバイダの種別でクライアントを振り分ける。Local と Runner は登録が無くてもよく、使おうとしたときに例外になる。</summary>
public sealed class RoutingLlmClient(OpenAiCompatibleClient http, ILocalLlmClient? local = null, IRunnerLlmClient? runner = null, LocalFallbackPromptOptions? localPrompt = null) : ILlmStreamingClient, IModelContextProbe, IJsonSchemaClient, IToolChoiceClient
{
    /// <inheritdoc />
    public Task<LlmChatResult> ChatStreamAsync(
        LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolSpec>? tools, string? keepAlive, string? reasoningEffort, Action<LlmDelta>? onDelta,
        LlmToolChoice toolChoice, CancellationToken ct)
        => provider.Kind switch
        {
            LlmProviderKind.Local => LocalChatAsync(provider, model, messages, tools, keepAlive, ct),
            LlmProviderKind.Runner => RunnerClient(provider).ChatStreamAsync(provider, model, messages, tools, keepAlive, reasoningEffort, onDelta, toolChoice, ct),
            _ => http.ChatStreamAsync(provider, model, messages, tools, keepAlive, reasoningEffort, onDelta, toolChoice, ct),
        };
    /// <summary>実効のコンテキスト長。Runner が未登録なら、例外にせず null。</summary>
    public Task<int?> GetModelContextTokensAsync(LlmProviderConfig provider, string model, CancellationToken ct = default)
        => provider.Kind switch
        {
            LlmProviderKind.Runner => runner?.GetModelContextTokensAsync(provider, model, ct) ?? Task.FromResult<int?>(null),
            _ => http.GetModelContextTokensAsync(provider, model, ct),
        };

    /// <summary>構造化出力。Local は非対応なので、スキーマ無しで呼ぶ。</summary>
    public Task<LlmChatResult> ChatWithJsonSchemaAsync(
        LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
        object jsonSchema, string? keepAlive = null, string? reasoningEffort = null, CancellationToken ct = default)
        => provider.Kind switch
        {
            LlmProviderKind.Local => LocalChatAsync(provider, model, messages, tools: null, keepAlive, ct),
            LlmProviderKind.Runner => RunnerClient(provider).ChatWithJsonSchemaAsync(provider, model, messages, jsonSchema, keepAlive, reasoningEffort, ct),
            _ => http.ChatWithJsonSchemaAsync(provider, model, messages, jsonSchema, keepAlive, reasoningEffort, ct),
        };

    private ILlmClient Pick(LlmProviderConfig provider) => provider.Kind switch
    {
        LlmProviderKind.Local => (ILlmClient?)local ?? throw new InvalidOperationException("Local プロバイダだが in-process クライアントが未登録です。"),
        LlmProviderKind.Runner => RunnerClient(provider),
        _ => http,
    };

    private IRunnerLlmClient RunnerClient(LlmProviderConfig provider) =>
        runner ?? throw new InvalidOperationException("Runner プロバイダだが Runner クライアント（IRunnerLlmClient）が未登録です。");

    /// <inheritdoc />
    public Task<LlmChatResult> ChatAsync(
        LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        => provider.Kind switch
        {
            LlmProviderKind.Local => LocalChatAsync(provider, model, messages, tools, keepAlive, ct),
            LlmProviderKind.Runner => RunnerClient(provider).ChatAsync(provider, model, messages, tools, keepAlive, ct),
            _ => http.ChatAsync(provider, model, messages, tools, keepAlive, ct),
        };

    /// <inheritdoc />
    public Task<LlmChatResult> ChatStreamAsync(
        LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolSpec>? tools, string? keepAlive, string? reasoningEffort, Action<LlmDelta>? onDelta, CancellationToken ct)
    {
        if (provider.Kind == LlmProviderKind.Local)
            return LocalChatAsync(provider, model, messages, tools, keepAlive, ct);
        if (provider.Kind == LlmProviderKind.Runner)
            return RunnerClient(provider).ChatStreamAsync(provider, model, messages, tools, keepAlive, reasoningEffort, onDelta, ct);
        return http.ChatStreamAsync(provider, model, messages, tools, keepAlive, reasoningEffort, onDelta, ct);
    }

    /// <summary>Local への呼び出しは必ずここを通し、<see cref="LocalFallbackPromptReducer"/> で一時的に縮約する。</summary>
    private Task<LlmChatResult> LocalChatAsync(
        LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolSpec>? tools, string? keepAlive, CancellationToken ct)
    {
        var client = local ?? throw new InvalidOperationException("Local プロバイダだが in-process クライアントが未登録です。");
        var (reducedMessages, reducedTools) = LocalFallbackPromptReducer.Reduce(messages, tools, localPrompt);
        return client.ChatAsync(provider, model, reducedMessages, reducedTools, keepAlive, ct);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
        => Pick(provider).ListModelsAsync(provider, ct);
}
