namespace SwiboStyle.Chat.Llm;

/// <summary>プロセス内で動く小型モデルのクライアント。<see cref="LlmProviderKind.Local"/> のプロバイダだけが使う。登録は任意。</summary>
public interface ILocalLlmClient : ILlmClient
{
    /// <summary>モデルを事前に読み込む。失敗しても例外を投げない。</summary>
    Task WarmUpAsync(CancellationToken ct = default);
}
