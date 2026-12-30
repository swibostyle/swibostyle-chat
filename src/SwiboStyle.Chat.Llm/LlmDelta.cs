namespace SwiboStyle.Chat.Llm;

/// <summary>ストリーミングで届く 1 片の種別。</summary>
public enum LlmDeltaKind
{
    /// <summary>思考。</summary>
    Reasoning,

    /// <summary>本文。</summary>
    Content,

    /// <summary>ツール呼び出しの生成中の断片。本文としては表示しない。</summary>
    ToolCall,

    /// <summary>ここまでのライブ表示を捨てて出し直す合図（<see cref="LlmRouter"/> が出し、本文は空）。Runner は送らない。</summary>
    Reset,
}

/// <summary>ストリーミングの 1 片。</summary>
public readonly record struct LlmDelta(LlmDeltaKind Kind, string Text)
{
    /// <summary>思考の片。</summary>
    public static LlmDelta Reasoning(string text) => new(LlmDeltaKind.Reasoning, text);
    /// <summary>本文の片。</summary>
    public static LlmDelta Content(string text) => new(LlmDeltaKind.Content, text);
    /// <summary>ツール呼び出しの片。</summary>
    public static LlmDelta ToolCall(string text) => new(LlmDeltaKind.ToolCall, text);

    /// <summary>ライブ表示を捨てる合図。</summary>
    public static readonly LlmDelta Reset = new(LlmDeltaKind.Reset, "");
}
