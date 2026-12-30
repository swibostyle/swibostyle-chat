namespace SwiboStyle.Chat.Agents;

/// <summary>ターン実行中の位相。表示の文言を決めるだけの値で、正しさの判定には使わない。</summary>
public enum ThinkingPhase
{
    /// <summary>モデルの最初の応答を待っている。</summary>
    Waiting,

    /// <summary>推論が流れている。</summary>
    Reasoning,

    /// <summary>本文が流れている。</summary>
    Generating,

    /// <summary>道具の呼び出しを生成している。</summary>
    ToolCallGenerating,

    /// <summary>道具を実行している。</summary>
    ToolRunning,

    /// <summary>投稿先を判定している。</summary>
    Classifying,

    /// <summary>引き継ぎの要約を作っている。</summary>
    Compacting,
}

/// <summary>思考の途中経過を流すプロセス内のイベント（保存しない）。</summary>
public sealed class AgentThinkingStream
{
    /// <summary>途中経過。TextSoFar はここまでの全文、Detail は位相の補足（道具の名前など）、Done はライブ表示を畳む合図。</summary>
    public readonly record struct ThinkingDelta(int ChannelId, int ActorId, ThinkingPhase Phase, string? Detail, string TextSoFar, bool Done);

    /// <summary>途中経過が更新されたときに発火する。</summary>
    public event Action<ThinkingDelta>? Updated;

    /// <summary>位相と、ここまでの全文を流す。</summary>
    public void Push(int channelId, int actorId, ThinkingPhase phase, string textSoFar, string? detail = null) =>
        Updated?.Invoke(new ThinkingDelta(channelId, actorId, phase, detail, textSoFar, Done: false));

    /// <summary>このターンのライブ表示を畳む。</summary>
    public void Done(int channelId, int actorId) =>
        Updated?.Invoke(new ThinkingDelta(channelId, actorId, ThinkingPhase.Waiting, null, string.Empty, Done: true));

    /// <summary>位相の表示の文言。</summary>
    public static string Label(ThinkingPhase phase, string? detail = null) => phase switch
    {
        ThinkingPhase.Waiting => "応答を待っています…",
        ThinkingPhase.Reasoning => "考え中…",
        ThinkingPhase.Generating => "生成中…",
        ThinkingPhase.ToolCallGenerating => "ツール呼び出しを生成中…",
        ThinkingPhase.ToolRunning => string.IsNullOrEmpty(detail) ? "ツール実行中…" : $"ツール実行中: {detail}",
        ThinkingPhase.Classifying => "投稿先を判定中…",
        ThinkingPhase.Compacting => "引き継ぎ資料を作成中（コンパクション）…",
        _ => "処理中…",
    };
}
