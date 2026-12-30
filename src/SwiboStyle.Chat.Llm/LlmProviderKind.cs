namespace SwiboStyle.Chat.Llm;

/// <summary>API プロバイダの種別。要求の形と、呼び出しの経路の分岐に使う。</summary>
public enum LlmProviderKind
{
    /// <summary>Ollama。</summary>
    Ollama,

    /// <summary>OpenAI。</summary>
    OpenAi,

    /// <summary>その他の OpenAI 互換のサーバ。</summary>
    OpenAiCompatible,

    /// <summary>プロセス内で動く小型のモデル（<see cref="ILocalLlmClient"/>）。</summary>
    Local,

    /// <summary>逆向きに接続してくる別プロセスの実行機（<see cref="Runner.IRunnerLlmClient"/>）。</summary>
    Runner,
}
