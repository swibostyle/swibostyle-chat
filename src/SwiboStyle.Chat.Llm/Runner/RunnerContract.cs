using System.Text.Json;

namespace SwiboStyle.Chat.Llm.Runner;

/// <summary>
/// Runner との通信の契約の定数。契約の型を変えたら <see cref="Version"/> を上げる。
/// Runner は別の機械で別の時に更新されるので、食い違いは登録時の接続拒否にする。
/// </summary>
public static class RunnerContract
{
    /// <summary>契約の版。</summary>
    public const int Version = 7;

    /// <summary>版を上げる基準。型や意味が変わるときに上げる。llama-server へ渡す引数の増減は <see cref="RunnerChatRequest.Extras"/> に載せるので上げない。</summary>
    public const string VersionBumpCriterion = "構造が変わるときだけ上げる。llama-server の引数は Extras で素通しする。";

    /// <summary>Hub のパス。</summary>
    public const string HubPath = "/hubs/runner";

    /// <summary>Runner の機械が自分の鍵を読む環境変数の名前。受ける側は、プロバイダごとに持つ鍵と登録時に照合する。</summary>
    public const string TokenEnvVar = "SAIBO_RUNNER_KEY";

    /// <summary>本人の会話ではない呼び出し（分類・要約など）が共有する <see cref="RunnerChatRequest.ActorKey"/>。</summary>
    public const string SystemActorKey = "system";
}

/// <summary>Runner が持つモデル 1 つの申告。ContextTokens は実効のコンテキスト長。</summary>
public sealed record RunnerModelInfo(string Name, int Slots, int? ContextTokens);

/// <summary>登録で Runner が名乗る情報。InstanceId はプロセスの起動ごと、Epoch は接続のたびに増える値。受ける側は、同じ InstanceId で古い Epoch の登録を捨てる。</summary>
public sealed record RunnerInfo(
    string Name, int ContractVersion, IReadOnlyList<RunnerModelInfo> Models,
    Guid InstanceId = default, long Epoch = 0);

/// <summary>
/// チャット開始の指示。ActorKey はスロット割り当ての鍵、Purpose は統計の分類。
/// Extras は llama-server へ素通しする引数。ただし Runner 自身が書く鍵は載せない（<c>LlamaServerClient.ReservedBodyKeys</c>）。
/// </summary>
public sealed record RunnerChatRequest(
    string Model,
    IReadOnlyList<LlmChatMessage> Messages,
    IReadOnlyList<LlmToolSpec>? Tools,
    string? ReasoningEffort,
    string? ActorKey,
    string Purpose,
    LlmToolChoice? ToolChoice = null,
    IReadOnlyDictionary<string, JsonElement>? Extras = null);

/// <summary><see cref="RunnerChatRequest.Extras"/> に載せる鍵の名前（llama-server の引数名そのもの）。</summary>
public static class RunnerExtras
{
    /// <summary>構造化出力の指定。</summary>
    public const string ResponseFormat = "response_format";
}

/// <summary>Runner を呼ぶ側の口。</summary>
public interface IRunnerClient
{
    /// <summary>チャットを始めさせる。</summary>
    Task StartChat(Guid requestId, RunnerChatRequest request);
    /// <summary>チャットを打ち切らせる。</summary>
    Task CancelChat(Guid requestId);

    /// <summary>全スロットの退避。</summary>
    Task SaveAllSlots();
}

/// <summary>Runner から呼ぶ側の口。応答は requestId で対応づける。</summary>
public interface IRunnerHub
{
    /// <summary>接続を登録する。</summary>
    Task Register(RunnerInfo info);
    /// <summary>生成の 1 片を届ける。</summary>
    Task ChatChunk(Guid requestId, LlmDelta delta);

    /// <summary>本文以外の生成（思考やツールの引数）が進んでいることを伝える。</summary>
    Task ChatActivity(Guid requestId);
    /// <summary>生成の完了を届ける。</summary>
    Task ChatCompleted(Guid requestId, LlmChatResult result);

    /// <summary>生成の失敗を報告する。kind は <see cref="LlmFailureKind"/> の名前（無ければ null）。数値ではなく名前で運ぶ。</summary>
    Task ChatFailed(Guid requestId, string error, string? kind);
}
