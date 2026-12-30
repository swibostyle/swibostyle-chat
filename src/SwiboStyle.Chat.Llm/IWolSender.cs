namespace SwiboStyle.Chat.Llm;

/// <summary>Wake-on-LAN のパケットを送る口。</summary>
public interface IWolSender
{
    /// <summary>mac 宛てのパケットを送る。broadcast が null なら 255.255.255.255。到達は確認せず、失敗しても例外を投げない。</summary>
    Task SendAsync(string mac, string? broadcast, CancellationToken ct = default);
}

/// <summary>何も送らない実装。</summary>
public sealed class NullWolSender : IWolSender
{
    /// <summary>共有のインスタンス。</summary>
    public static readonly NullWolSender Instance = new();
    /// <inheritdoc />
    public Task SendAsync(string mac, string? broadcast, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>WOL を送ったあと、同じプロバイダを再試行して起床を待つ方針。</summary>
public sealed record WolPolicy(int Attempts, TimeSpan Interval)
{
    /// <summary>既定の方針（10 回、1 秒間隔）。</summary>
    public static readonly WolPolicy Default = new(10, TimeSpan.FromSeconds(1));

    /// <summary>Runner の再試行の回数。電源投入からの起動と再接続を待てるように、長くする。</summary>
    public int RunnerAttempts { get; init; } = 24;

    /// <summary>Runner の再試行の間隔。</summary>
    public TimeSpan RunnerInterval { get; init; } = TimeSpan.FromSeconds(5);
}
