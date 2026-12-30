namespace SwiboStyle.Chat.Llm;

/// <summary>
/// 登録されたプロバイダの実行時の一覧（優先度の降順）。差し替えは参照の入れ替えで行う。
/// 最大の優先度がプライマリ、最小がフォールバック。
/// </summary>
public sealed class LlmProviderRegistry
{
    private volatile IReadOnlyList<LlmProviderConfig> _providers = [];
    private volatile IReadOnlyList<LlmProviderConfig> _defaultChain = [];

    /// <summary>優先度の降順に並んだすべてのプロバイダ。</summary>
    public IReadOnlyList<LlmProviderConfig> Ordered => _providers;

    /// <summary>既定のルーティングに使うプロバイダ（<c>ExcludeFromDefaultRouting</c> を除く）。</summary>
    public IReadOnlyList<LlmProviderConfig> DefaultChain => _defaultChain;

    /// <summary>登録されたプロバイダの数。</summary>
    public int Count => _providers.Count;

    /// <summary>最優先のプロバイダ。</summary>
    public LlmProviderConfig? Primary => _providers.Count > 0 ? _providers[0] : null;

    /// <summary>最小の優先度のプロバイダ。</summary>
    public LlmProviderConfig? Fallback => _providers.Count > 0 ? _providers[^1] : null;

    /// <summary>全プロバイダを差し替える。同じ優先度は Id の昇順。</summary>
    public void ReplaceAll(IEnumerable<LlmProviderConfig> providers)
    {
        var ordered = providers.OrderByDescending(p => p.Priority).ThenBy(p => p.Id).ToList();
        _providers = ordered;
        _defaultChain = ordered.Where(p => !p.ExcludeFromDefaultRouting).ToList();
    }
}
