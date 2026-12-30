namespace SwiboStyle.Chat.Llm.Health;

/// <summary>プロバイダ・モデル・用途ごとの Ollama の統計の写し。</summary>
public sealed record LlmServerStatsSnapshot(
    string Provider, string Model, string Purpose, double? EmaPrefillTokPerSec, double? EmaDecodeTokPerSec,
    long? LastLoadDurationNs, int? LastPromptEvalCount, int CallCount, long LastUpdatedTsUnix);

/// <summary>Ollama の統計を、プロバイダ・モデル・用途ごとに指数移動平均で持つ。用途を分けるのは、大きさの違うプロンプトが混ざると比べられないため。</summary>
public sealed class LlmServerStatsRegistry
{
    /// <summary>指数移動平均の係数。</summary>
    public const double Alpha = 0.3;

    private sealed class Entry(string provider, string model, string purpose)
    {
        public string Provider { get; } = provider;
        public string Model { get; } = model;
        public string Purpose { get; } = purpose;
        public double? EmaPrefillTokPerSec;
        public double? EmaDecodeTokPerSec;
        public long? LastLoadDurationNs;
        public int? LastPromptEvalCount;
        public int CallCount;
        public long LastUpdatedTsUnix;
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _entries = [];

    private static string Key(string provider, string model, string purpose) => $"{provider}/{model}/{purpose}";

    /// <summary>指数移動平均の 1 歩。</summary>
    internal static double Ema(double? current, double sample, double alpha)
        => current is { } c ? (alpha * sample) + ((1 - alpha) * c) : sample;

    /// <summary>統計を記録する。分母が無いか 0 の値は、速度の更新に使わない。</summary>
    public void Report(string provider, string model, string purpose, OllamaServerStats stats, long nowUnix)
    {
        lock (_lock)
        {
            var key = Key(provider, model, purpose);
            if (!_entries.TryGetValue(key, out var entry))
                _entries[key] = entry = new Entry(provider, model, purpose);

            if (stats.PromptEvalCount is > 0 && stats.PromptEvalDurationNs is > 0)
            {
                var sample = stats.PromptEvalCount.Value / (stats.PromptEvalDurationNs.Value / 1_000_000_000.0);
                entry.EmaPrefillTokPerSec = Ema(entry.EmaPrefillTokPerSec, sample, Alpha);
            }
            if (stats.EvalCount is > 0 && stats.EvalDurationNs is > 0)
            {
                var sample = stats.EvalCount.Value / (stats.EvalDurationNs.Value / 1_000_000_000.0);
                entry.EmaDecodeTokPerSec = Ema(entry.EmaDecodeTokPerSec, sample, Alpha);
            }

            entry.LastLoadDurationNs = stats.LoadDurationNs;
            entry.LastPromptEvalCount = stats.PromptEvalCount;
            entry.CallCount++;
            entry.LastUpdatedTsUnix = nowUnix;
        }
    }

    /// <summary>現在の状態の写しを返す。</summary>
    public IReadOnlyList<LlmServerStatsSnapshot> Snapshot()
    {
        lock (_lock)
        {
            return _entries.Values.Select(e => new LlmServerStatsSnapshot(
                e.Provider, e.Model, e.Purpose, e.EmaPrefillTokPerSec, e.EmaDecodeTokPerSec,
                e.LastLoadDurationNs, e.LastPromptEvalCount, e.CallCount, e.LastUpdatedTsUnix)).ToList();
        }
    }
}
