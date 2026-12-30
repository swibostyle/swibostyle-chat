namespace SwiboStyle.Chat.Llm;

/// <summary>
/// この非同期の流れがリースを持っているプロバイダを伝える。
/// 流れの内側の補助の LLM 呼び出しが、自分のリースが塞ぐスロットを待ってデッドロックするのを防ぐ。
/// </summary>
public static class ProviderLeaseScope
{
    private static readonly AsyncLocal<string?> Ambient = new();
    private static readonly AsyncLocal<int?> AmbientActor = new();

    /// <summary>いまの流れが持つリースのプロバイダ名（無ければ null）。</summary>
    public static string? Current => Ambient.Value;

    /// <summary>いまの流れを実行している ActorKey。表示専用。</summary>
    public static int? CurrentActorKey => AmbientActor.Value;

    /// <summary>リース先を設定する。戻り値の破棄で外側の値に戻る。</summary>
    public static IDisposable Enter(string providerName)
    {
        var previous = Ambient.Value;
        Ambient.Value = providerName;
        return new Restore(() => Ambient.Value = previous);
    }

    /// <summary>実行している ActorKey を設定する。戻り値の破棄で外側の値に戻る。</summary>
    public static IDisposable EnterActor(int actorKey)
    {
        var previous = AmbientActor.Value;
        AmbientActor.Value = actorKey;
        return new Restore(() => AmbientActor.Value = previous);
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
