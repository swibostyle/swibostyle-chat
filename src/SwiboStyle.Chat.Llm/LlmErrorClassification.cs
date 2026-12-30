namespace SwiboStyle.Chat.Llm;

/// <summary>失敗の本文から失敗の種類を判定する。HTTP と Runner の両方の経路で使う。</summary>
public static class LlmErrorClassification
{
    /// <summary>コンテキストや KV キャッシュの超過を示す語（小文字で照合）。</summary>
    private static readonly string[] ContextOverflowMarkers =
    {
        "nokvslot", "kv slot", "kv cache", "n_ctx", "context length", "context_length",
        "context window", "exceeds the context", "exceed the context", "prompt is too long",
    };

    /// <summary>本文がコンテキスト超過を示せば <see cref="LlmFailureKind.ContextOverflow"/>、ほかは <see cref="LlmFailureKind.HttpStatus"/>。</summary>
    public static LlmFailureKind ClassifyErrorBody(string? detail)
    {
        if (string.IsNullOrEmpty(detail))
            return LlmFailureKind.HttpStatus;
        var d = detail.ToLowerInvariant();
        foreach (var marker in ContextOverflowMarkers)
            if (d.Contains(marker, StringComparison.Ordinal))
                return LlmFailureKind.ContextOverflow;
        return LlmFailureKind.HttpStatus;
    }

    /// <summary>
    /// Runner が報告した失敗の種類を決める。コンテキスト超過の語があればそれを優先する。
    /// 到達性の種類（Idle・Disconnected）は HttpStatus に丸める。Runner が答えた以上、到達はできているため（丸めないと、起きている機械へ WOL を送る）。
    /// </summary>
    public static LlmFailureKind ClassifyRunnerFailure(string? error, string? reportedKind)
    {
        if (ClassifyErrorBody(error) == LlmFailureKind.ContextOverflow)
            return LlmFailureKind.ContextOverflow;
        // 名前の完全一致だけを受ける。Enum.TryParse は数値も通すため。
        foreach (var kind in Enum.GetValues<LlmFailureKind>())
        {
            if (kind.ToString() == reportedKind)
                return kind is LlmFailureKind.Idle or LlmFailureKind.Disconnected ? LlmFailureKind.HttpStatus : kind;
        }
        return LlmFailureKind.HttpStatus;
    }
}
