namespace SwiboStyle.Chat.Agents;

/// <summary>
/// 本文に書かれたまま実行されなかった呼び出しについて、「まだ起きていない状態」を名乗る文の表。
/// 「実行されませんでした」だけだと、モデルは実行済みとして先へ進みがちなので、状態を添える。
/// 表のキーは <see cref="ToolNameMatch.Normalize"/> で正規化した道具名。
/// </summary>
public sealed class ToolEndStates(IReadOnlyDictionary<string, string> table)
{
    /// <summary>空の表（どの道具も汎用の一文になる）。</summary>
    public static ToolEndStates Empty { get; } = new(new Dictionary<string, string>(StringComparer.Ordinal));

    /// <summary>道具名（書かれたままの綴りでよい）の状態の一文。表に無ければ汎用の文。</summary>
    public string Describe(string toolName)
    {
        var key = ToolNameMatch.Normalize(toolName);
        return table.TryGetValue(key, out var s) ? s : $"{toolName} の効果はまだ何も起きていません";
    }
}
