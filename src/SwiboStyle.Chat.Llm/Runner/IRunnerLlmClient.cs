namespace SwiboStyle.Chat.Llm.Runner;

/// <summary>逆向きに接続した Runner へ送るクライアントの口。実装は接続を受ける側が持ち、登録が無ければ Runner の経路は使わない。</summary>
public interface IRunnerLlmClient : ILlmStreamingClient, IModelContextProbe, IToolChoiceClient, IJsonSchemaClient
{
}
