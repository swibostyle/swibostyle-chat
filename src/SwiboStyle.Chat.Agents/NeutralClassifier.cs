using Microsoft.Extensions.Logging;
using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Agents;

/// <summary>キャラクターを持たない分類の呼び出し。JSON を受理できなければやり直し、呼び出しに失敗したら諦める。</summary>
public sealed class NeutralClassifier(LlmRouter router, ILogger logger)
{
    /// <summary>分類する。Ok が false なら、呼び出し側は決定的な代わりの判断に倒す。</summary>
    public async Task<(bool Ok, T Value)> ClassifyAsync<T>(
        string prompt, object jsonSchema, Func<string, (bool Ok, T Value)> parse, int maxAttempts, CancellationToken ct)
    {
        var outcome = await ClassifyDetailedAsync(prompt, jsonSchema, parse, maxAttempts, ct);
        return (outcome.Ok, outcome.Value);
    }

    /// <summary>分類し、使った経路と失敗の理由も返す。</summary>
    public async Task<ClassifierOutcome<T>> ClassifyDetailedAsync<T>(
        string prompt, object jsonSchema, Func<string, (bool Ok, T Value)> parse, int maxAttempts, CancellationToken ct)
    {
        string? route = null;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            try
            {
                var attemptPrompt = attempt == 0 ? prompt
                    : prompt + "\n前回 JSON を読み取れませんでした。指定の形の JSON 1行だけを返してください。";
                var msgs = new List<LlmChatMessage> { new("user", attemptPrompt) };
                var turn = await router.ChatAsync(msgs, tools: null, false, RoutingMode.Normal,
                    preferredModel: null, preferredProvider: null, null, "none", ct, jsonSchema: jsonSchema, purpose: "classifier");
                route = $"{turn.ProviderName}/{turn.Model}";
                var content = ThinkTags.Strip(turn.Result.Content ?? "");
                var parsed = parse(content);
                if (parsed.Ok)
                    return new(true, parsed.Value, route, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "中立分類器の呼び出しに失敗。決定論フォールバックに倒します。");
                return new(false, default!, route, "呼び出し失敗");
            }
        }
        return new(false, default!, route, "パース失敗");
    }
}

/// <summary>分類の結果。Route は「プロバイダ/モデル」、Failure は失敗の理由。</summary>
public readonly record struct ClassifierOutcome<T>(bool Ok, T Value, string? Route, string? Failure);
