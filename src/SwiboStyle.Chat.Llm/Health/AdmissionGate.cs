namespace SwiboStyle.Chat.Llm.Health;

/// <summary>作業を始めるかどうか。Defer は今回は始めない。</summary>
public enum AdmissionDecision
{
    /// <summary>始める。</summary>
    Proceed,

    /// <summary>今回は始めない。</summary>
    Defer,
}

/// <summary>ヘルスに基づく入場の判定。Medium だけは、使える候補が 1 つも無ければ Defer にする。maxWaitSeconds を超えて待った作業は始める。</summary>
public static class AdmissionGate
{
    /// <summary>candidateColors は候補ごとの色（null は未知の名前で、使える扱い）。空のリストは Proceed。</summary>
    public static AdmissionDecision Decide(
        WorkTier tier, IReadOnlyList<ProviderHealthColor?> candidateColors,
        long itemTsUnix, long nowUnix, long maxWaitSeconds)
    {
        if (tier != WorkTier.Medium || candidateColors.Count == 0)
            return AdmissionDecision.Proceed;
        var usable = candidateColors.Any(c => c is null
            or ProviderHealthColor.Green or ProviderHealthColor.Amber or ProviderHealthColor.Unknown);
        if (usable)
            return AdmissionDecision.Proceed;
        return nowUnix - itemTsUnix > maxWaitSeconds ? AdmissionDecision.Proceed : AdmissionDecision.Defer;
    }
}
