
namespace SwiboStyle.Chat.Llm;

/// <summary>ルーティングに使うモデルの情報。Rank は大きいほど高性能。ContextTokens は実効のコンテキスト長（null は不明）。</summary>
public sealed record LlmModelInfo(string Name, bool SupportsVision, int Rank = 0, string? KeepAlive = null, int? ContextTokens = null);

/// <summary>プロバイダの実行時の設定。<see cref="ApiKey"/> は平文で渡す。</summary>
public sealed record LlmProviderConfig(
    int Id,
    string Name,
    LlmProviderKind Kind,
    string BaseUrl,
    string? ApiKey,
    int Priority,
    IReadOnlyList<LlmModelInfo> Models,
    bool ExcludeFromDefaultRouting = false,
    int? DailyCallBudget = null,
    string? DefaultKeepAlive = null,
    string? WolMac = null,
    string? WolBroadcast = null,
    int? WolStartMinuteOfDay = null,
    int? WolEndMinuteOfDay = null,
    int MaxConcurrent = 1,
    bool AcceptsBackgroundTasks = true)
{
    /// <summary>vision に対応するモデルがあるか。</summary>
    public bool HasVision => Models.Any(m => m.SupportsVision);

    /// <summary>WOL の設定（MAC）があるか。</summary>
    public bool WolEnabled => !string.IsNullOrWhiteSpace(WolMac);

    /// <summary>いまが WOL の対応時間帯か。開始と終了がともに null なら常時。</summary>
    public bool IsWolWindow(int nowMinuteOfDay)
    {
        if (!WolEnabled)
            return false;
        if (WolStartMinuteOfDay is not int start || WolEndMinuteOfDay is not int end)
            return true;
        return WorkHours.IsWithin(nowMinuteOfDay, start, end);
    }

    private IEnumerable<LlmModelInfo> Eligible(bool requireVision) =>
        Models.Where(m => !requireVision || m.SupportsVision);

    /// <summary>要件に合う中で Rank が最大のモデル。同じ Rank は登録順。</summary>
    public LlmModelInfo? BestModel(bool requireVision) =>
        Eligible(requireVision).OrderByDescending(m => m.Rank).FirstOrDefault();

    /// <summary>要件に合う中で Rank が最小のモデル。</summary>
    public LlmModelInfo? LeastModel(bool requireVision) =>
        Eligible(requireVision).OrderBy(m => m.Rank).FirstOrDefault();

    /// <summary>名前と要件に合うモデル。</summary>
    public LlmModelInfo? FindModel(string name, bool requireVision) =>
        Eligible(requireVision).FirstOrDefault(m => m.Name == name);

    /// <summary>ロード済みで要件に合う中の、Rank が最大のモデル。</summary>
    public LlmModelInfo? BestHot(IReadOnlySet<string> loaded, bool requireVision) =>
        Eligible(requireVision).Where(m => loaded.Contains(m.Name)).OrderByDescending(m => m.Rank).FirstOrDefault();

    /// <summary>モデルの keep_alive（モデル、次にプロバイダの既定）。</summary>
    public string? KeepAliveFor(LlmModelInfo model) => model.KeepAlive ?? DefaultKeepAlive;
}
