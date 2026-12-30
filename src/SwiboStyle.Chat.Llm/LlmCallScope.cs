namespace SwiboStyle.Chat.Llm;

/// <summary>いまの LLM 呼び出しの purpose（統計の分類）を、非同期の流れで伝える。</summary>
public static class LlmCallScope
{
    private static readonly AsyncLocal<string?> AmbientPurpose = new();

    /// <summary>いまの purpose（無ければ null）。</summary>
    public static string? CurrentPurpose => AmbientPurpose.Value;

    /// <summary>purpose を設定する。戻り値の破棄で外側の値に戻る。</summary>
    public static IDisposable EnterPurpose(string purpose)
    {
        var previous = AmbientPurpose.Value;
        AmbientPurpose.Value = purpose;
        return new Restore(() => AmbientPurpose.Value = previous);
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                restore();
        }
    }
}
