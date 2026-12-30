
namespace SwiboStyle.Chat.Llm;

/// <summary>フォールバック（最小優先度）のプロバイダだけを外部の設定で上書きする。登録が空でエンドポイントがあれば、Ollama のプロバイダを 1 つ作る。</summary>
public static class LlmFallbackOverride
{
    /// <summary>上書きする。3 つの値がすべて空なら何も変えない。</summary>
    public static void Apply(List<LlmProviderConfig> configs, string? endpoint, string? model, string? visionModel)
    {
        var hasEndpoint = !string.IsNullOrEmpty(endpoint);
        var hasModel = !string.IsNullOrEmpty(model);
        var hasVision = !string.IsNullOrEmpty(visionModel);
        if (!hasEndpoint && !hasModel && !hasVision)
            return;

        if (configs.Count == 0)
        {
            if (!hasEndpoint)
                return;
            configs.Add(new LlmProviderConfig(
                Id: 0, Name: "fallback (config)", Kind: LlmProviderKind.Ollama, BaseUrl: endpoint!,
                ApiKey: null, Priority: 0, Models: BuildModels(model, visionModel, hasModel, hasVision)));
            return;
        }

        var idx = 0;
        for (var i = 1; i < configs.Count; i++)
        {
            if (configs[i].Priority < configs[idx].Priority ||
                (configs[i].Priority == configs[idx].Priority && configs[i].Id < configs[idx].Id))
                idx = i;
        }

        var fb = configs[idx];
        var newBaseUrl = hasEndpoint ? endpoint! : fb.BaseUrl;
        var newModels = (hasModel || hasVision) ? BuildModels(model, visionModel, hasModel, hasVision) : fb.Models;
        configs[idx] = fb with { BaseUrl = newBaseUrl, Models = newModels };
    }

    private static List<LlmModelInfo> BuildModels(string? model, string? visionModel, bool hasModel, bool hasVision)
    {
        var models = new List<LlmModelInfo>();
        if (hasModel)
            models.Add(new LlmModelInfo(model!, false));
        if (hasVision)
            models.Add(new LlmModelInfo(visionModel!, true));
        return models;
    }
}
