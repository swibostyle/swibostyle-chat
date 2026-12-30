namespace SwiboStyle.Chat.Llm;

/// <summary>Runner（逆向きの接続で登録する実行機）の在席をルータに見せる口。</summary>
public interface IRunnerPresence
{
    /// <summary>そのプロバイダの Runner が接続中か。分からない、または対象外なら null（再接続を待たずに次の候補へ進む）。</summary>
    bool? IsConnected(string providerName);

    /// <summary>接続を受ける側が起動した時刻（Unix 秒）。起動直後かどうかの判定に使う。</summary>
    long HostStartedTsUnix { get; }
}

/// <summary>在席が分からない既定の実装。起動時刻は 0 なので、起動直後の猶予には入らない。</summary>
public sealed class NullRunnerPresence : IRunnerPresence
{
    /// <summary>共有のインスタンス。</summary>
    public static readonly NullRunnerPresence Instance = new();
    /// <inheritdoc />
    public bool? IsConnected(string providerName) => null;
    /// <inheritdoc />
    public long HostStartedTsUnix => 0;
}

/// <summary>まだ登録し終えていない Runner を短く待つ方針。起動直後の待ちの終端は「起動時刻 + StartupGrace」に固定し、呼び出しごとに積み上げない。</summary>
public sealed record RunnerGracePolicy(TimeSpan StartupGrace, TimeSpan PollInterval)
{
    /// <summary>要求の途中で切断された Runner の再接続を待つ上限。WOL の起床待ちに乗らないときだけ使う。0 で無効。</summary>
    public TimeSpan DisconnectWait { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>既定の方針。</summary>
    public static readonly RunnerGracePolicy Default = new(TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(2));
}
