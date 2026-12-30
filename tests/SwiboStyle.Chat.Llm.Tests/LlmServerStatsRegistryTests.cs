using SwiboStyle.Chat.Llm;
using SwiboStyle.Chat.Llm.Health;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmServerStatsRegistryTests
{
    [Fact]
    public void Ema_FirstSample_ReturnsSampleAsIs()
    {
        var result = LlmServerStatsRegistry.Ema(current: null, sample: 20.0, alpha: 0.3);
        Assert.Equal(20.0, result);
    }

    [Fact]
    public void Ema_SecondSample_WeightsByAlpha()
    {
        var result = LlmServerStatsRegistry.Ema(current: 20.0, sample: 30.0, alpha: 0.3);
        Assert.Equal(23.0, result, 3);
    }

    [Fact]
    public void Report_ComputesEmaFromServerStats()
    {
        var registry = new LlmServerStatsRegistry();
        var stats = new OllamaServerStats(
            LoadDurationNs: 300_000_000, PromptEvalCount: 100, PromptEvalDurationNs: 500_000_000,
            EvalCount: 50, EvalDurationNs: 1_000_000_000, TotalDurationNs: 1_800_000_000);
        registry.Report("ollama-main", "qwen3:8b", "chat", stats, nowUnix: 1000);

        var snap = Assert.Single(registry.Snapshot());
        Assert.Equal("ollama-main", snap.Provider);
        Assert.Equal("qwen3:8b", snap.Model);
        Assert.Equal("chat", snap.Purpose);
        Assert.NotNull(snap.EmaPrefillTokPerSec);
        Assert.Equal(200.0, snap.EmaPrefillTokPerSec!.Value, 3);
        Assert.NotNull(snap.EmaDecodeTokPerSec);
        Assert.Equal(50.0, snap.EmaDecodeTokPerSec!.Value, 3);
        Assert.Equal(300_000_000, snap.LastLoadDurationNs);
        Assert.Equal(100, snap.LastPromptEvalCount);
        Assert.Equal(1, snap.CallCount);
        Assert.Equal(1000, snap.LastUpdatedTsUnix);
    }

    [Fact]
    public void Report_NullOrZeroDurations_DoesNotUpdateTokPerSec_AndDoesNotCrash()
    {
        var registry = new LlmServerStatsRegistry();
        var stats = new OllamaServerStats(
            LoadDurationNs: 100, PromptEvalCount: 10, PromptEvalDurationNs: null,
            EvalCount: 5, EvalDurationNs: 0, TotalDurationNs: 100);
        registry.Report("p", "m", "chat", stats, nowUnix: 1);

        var snap = Assert.Single(registry.Snapshot());
        Assert.Null(snap.EmaPrefillTokPerSec);
        Assert.Null(snap.EmaDecodeTokPerSec);
        Assert.Equal(10, snap.LastPromptEvalCount);
        Assert.Equal(1, snap.CallCount);
    }

    [Fact]
    public void Snapshot_ReturnsEntriesAcrossMultipleProvidersAndModels()
    {
        var registry = new LlmServerStatsRegistry();
        registry.Report("p1", "m1", "chat", new OllamaServerStats(null, null, null, null, null, null), nowUnix: 1);
        registry.Report("p2", "m2", "chat", new OllamaServerStats(null, null, null, null, null, null), nowUnix: 2);

        var snap = registry.Snapshot();
        Assert.Equal(2, snap.Count);
        Assert.Contains(snap, s => s.Provider == "p1" && s.Model == "m1");
        Assert.Contains(snap, s => s.Provider == "p2" && s.Model == "m2");
    }

    [Fact]
    public void Report_SameProviderAndModel_DifferentPurpose_CreatesSeparateEntries()
    {
        var registry = new LlmServerStatsRegistry();
        var stats = new OllamaServerStats(
            LoadDurationNs: 300_000_000, PromptEvalCount: 100, PromptEvalDurationNs: 500_000_000,
            EvalCount: 50, EvalDurationNs: 1_000_000_000, TotalDurationNs: 1_800_000_000);
        registry.Report("ollama-main", "qwen3:8b", "chat", stats, nowUnix: 1000);
        registry.Report("ollama-main", "qwen3:8b", "classifier", stats, nowUnix: 1001);

        var snap = registry.Snapshot();
        Assert.Equal(2, snap.Count);
        Assert.Contains(snap, s => s.Provider == "ollama-main" && s.Model == "qwen3:8b" && s.Purpose == "chat");
        Assert.Contains(snap, s => s.Provider == "ollama-main" && s.Model == "qwen3:8b" && s.Purpose == "classifier");
    }
}
