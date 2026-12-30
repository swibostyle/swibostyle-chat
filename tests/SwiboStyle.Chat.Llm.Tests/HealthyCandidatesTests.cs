using SwiboStyle.Chat.Llm.Health;

namespace SwiboStyle.Chat.Llm.Tests;

public class HealthyCandidatesTests
{
    [Fact]
    public void GrayとRedは候補から外れる()
    {
        IReadOnlyList<string> candidates = ["main", "sub", "other"];
        IReadOnlyList<ProviderHealthColor?> colors =
            [ProviderHealthColor.Gray, ProviderHealthColor.Green, ProviderHealthColor.Red];

        Assert.Equal(["sub"], HealthyCandidates.Filter(candidates, colors));
    }

    [Fact]
    public void Amber_Unknown_未知名は使える扱いで残る()
    {
        IReadOnlyList<string> candidates = ["amber", "unknown", "unregistered"];
        IReadOnlyList<ProviderHealthColor?> colors =
            [ProviderHealthColor.Amber, ProviderHealthColor.Unknown, null];

        Assert.Equal(candidates, HealthyCandidates.Filter(candidates, colors));
    }

    [Fact]
    public void 全滅なら元の並びをそのまま返す()
    {
        IReadOnlyList<string> candidates = ["main", "sub"];
        IReadOnlyList<ProviderHealthColor?> colors = [ProviderHealthColor.Gray, ProviderHealthColor.Red];

        Assert.Equal(candidates, HealthyCandidates.Filter(candidates, colors));
    }

    [Fact]
    public void 残す候補の順序は元のまま()
    {
        IReadOnlyList<string> candidates = ["a", "b", "c", "d"];
        IReadOnlyList<ProviderHealthColor?> colors =
            [ProviderHealthColor.Green, ProviderHealthColor.Red, ProviderHealthColor.Amber, ProviderHealthColor.Gray];

        Assert.Equal(["a", "c"], HealthyCandidates.Filter(candidates, colors));
    }

    [Fact]
    public void 長さが食い違うときは判定せず元のまま()
    {
        IReadOnlyList<string> candidates = ["a", "b"];
        IReadOnlyList<ProviderHealthColor?> colors = [ProviderHealthColor.Gray];

        Assert.Equal(candidates, HealthyCandidates.Filter(candidates, colors));
    }

    [Fact]
    public void Disabledも割り当て対象外()
    {
        Assert.False(HealthyCandidates.IsUsable(ProviderHealthColor.Disabled));
        Assert.False(HealthyCandidates.IsUsable(ProviderHealthColor.Red));
        Assert.False(HealthyCandidates.IsUsable(ProviderHealthColor.Gray));
        Assert.True(HealthyCandidates.IsUsable(ProviderHealthColor.Green));
    }
}
