namespace SwiboStyle.Chat.Llm.Health;

/// <summary>リースの候補から使えない先を落とす。1 つも残らなければ元の並びを返す（候補を空にすると、待機者に永久に付与されない）。</summary>
public static class HealthyCandidates
{
    /// <summary>colors は candidates と同じ並び。長さが違えば元の並びを返す。</summary>
    public static IReadOnlyList<string> Filter(
        IReadOnlyList<string> candidates, IReadOnlyList<ProviderHealthColor?> colors)
    {
        if (candidates.Count != colors.Count)
            return candidates;

        var usable = new List<string>(candidates.Count);
        for (var i = 0; i < candidates.Count; i++)
        {
            if (IsUsable(colors[i]))
                usable.Add(candidates[i]);
        }
        return usable.Count > 0 ? usable : candidates;
    }

    /// <summary>その色のプロバイダに割り当ててよいか。</summary>
    public static bool IsUsable(ProviderHealthColor? color) => color
        is null or ProviderHealthColor.Green or ProviderHealthColor.Amber or ProviderHealthColor.Unknown;
}
