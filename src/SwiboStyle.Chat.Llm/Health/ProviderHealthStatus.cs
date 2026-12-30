using System.Net;

namespace SwiboStyle.Chat.Llm.Health;

/// <summary>疎通の状態の表示の色。</summary>
public enum ProviderHealthColor
{
    /// <summary>未確認。</summary>
    Unknown,

    /// <summary>オンライン。</summary>
    Green,

    /// <summary>オフラインだが、WOL で起こせる。</summary>
    Amber,

    /// <summary>直近の呼び出しがエラー。</summary>
    Red,

    /// <summary>オフラインで、WOL できない。</summary>
    Gray,

    /// <summary>無効。</summary>
    Disabled,
}

/// <summary>疎通の状態から表示の色を導く。</summary>
public static class ProviderHealthStatus
{
    /// <summary>
    /// プローブの HTTP の応答を (到達, ps を読めるか) に分ける。
    /// 404・405・501 と、Ollama の ps への 401・403 は、口が無いだけなので到達扱い（Ollama のクラウドは鍵があっても 401 を返す）。
    /// OpenAI 互換の <c>/models</c> への 401・403 と、429・5xx はオフライン。
    /// </summary>
    public static (bool Online, bool PsKnown) ClassifyProbe(HttpStatusCode status, bool isOllama)
    {
        var ok = (int)status is >= 200 and <= 299;
        if (!ok)
        {
            var routeMissing = status is HttpStatusCode.NotFound
                or HttpStatusCode.MethodNotAllowed
                or HttpStatusCode.NotImplemented
                || (isOllama && status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
            return (routeMissing, false);
        }
        return (true, isOllama);
    }

    /// <summary>口が無いと分かった相手を、再び確かめてよいか。確認を止めたままにしないための間隔。</summary>
    public static bool ShouldRetryMissingRoute(long lastProbeTsUnix, long nowUnix, long retrySeconds)
        => lastProbeTsUnix <= 0 || nowUnix - lastProbeTsUnix >= retrySeconds || nowUnix < lastProbeTsUnix;

    /// <summary>直近の呼び出しエラーがまだ有効か。秒の精度では順序が決まらないので、記録した順（LastCallWasError）を使う。</summary>
    public static bool IsRecentCallError(ProviderHealthSnapshot s, long nowUnix, long windowSeconds)
        => s.LastCallWasError && s.LastCallErrorTsUnix > 0 && nowUnix - s.LastCallErrorTsUnix <= windowSeconds;

    /// <summary>色を決める。優先順は Disabled、Red、Green、Amber か Gray、Unknown。</summary>
    public static ProviderHealthColor Classify(bool enabled, bool? online, bool recentCallError, bool wolWakeableNow)
    {
        if (!enabled)
            return ProviderHealthColor.Disabled;
        if (recentCallError)
            return ProviderHealthColor.Red;
        return online switch
        {
            true => ProviderHealthColor.Green,
            false => wolWakeableNow ? ProviderHealthColor.Amber : ProviderHealthColor.Gray,
            null => ProviderHealthColor.Unknown,
        };
    }

    /// <summary>実行時の設定と台帳から色を決める。台帳に無ければ Unknown、Local は常に Green。</summary>
    public static ProviderHealthColor ColorFor(
        LlmProviderConfig config,
        IReadOnlyDictionary<string, ProviderHealthSnapshot> snapshot,
        long nowUnix, int nowMinuteOfDay, long redWindowSeconds)
    {
        if (config.Kind == LlmProviderKind.Local)
            return ProviderHealthColor.Green;
        if (!snapshot.TryGetValue(config.Name, out var s))
            return ProviderHealthColor.Unknown;
        return Classify(enabled: true, s.Online, IsRecentCallError(s, nowUnix, redWindowSeconds), config.IsWolWindow(nowMinuteOfDay));
    }
}
