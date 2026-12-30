namespace SwiboStyle.Chat.Llm;

/// <summary><see cref="LocalFallbackPromptReducer"/> が system に入れる文面。利用側の事情に合わせて差し替える。</summary>
public sealed class LocalFallbackPromptOptions
{
    /// <summary>小型モデル向けの固定の指示。</summary>
    public string SystemPrompt { get; set; } =
        "あなたは省リソースのローカルモデルです。以下を厳守してください。\n" +
        "- 最終応答は1メッセージだけ返す。\n" +
        "- 他ユーザの発言・会話ログの続きを生成しない。\n" +
        "- 同じ文・段落を繰り返さない。\n" +
        "- tool_result に無い事実を推論しない。\n" +
        "- 添付画像がある場合はその内容を直接確認して報告する（画像を無視して過去の文字情報だけで推論しない）。";

    /// <summary>固定の指示の後ろに足す文面（してはいけない推論の例など）。空なら足さない。</summary>
    public string ForbiddenInference { get; set; } = "";
}
