namespace SwiboStyle.Chat.Llm.Health;

/// <summary>疎通の監視の設定。</summary>
public sealed class ProviderHealthOptions
{
    /// <summary>能動的なポーリングを行うか。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>ポーリングの周期（秒）。</summary>
    public int IntervalSeconds { get; set; } = 60;

    /// <summary>直近の呼び出しエラーを Red とみなす時間（分）。</summary>
    public int RedWindowMinutes { get; set; } = 5;

    /// <summary>1 回のプローブのタイムアウト（秒）。</summary>
    public int ProbeTimeoutSeconds { get; set; } = 3;
}
