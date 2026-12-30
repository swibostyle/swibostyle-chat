namespace SwiboStyle.Chat.Agents;

/// <summary>道具の実行の結果の区分。利用側が値の名前を保存するので、名前と並びを変えない。</summary>
public enum ToolStatus
{
    /// <summary>要求どおりに実行した。</summary>
    Ok,

    /// <summary>実行したが、注意や調整がある（副作用は起きた）。</summary>
    Warning,

    /// <summary>副作用なしで失敗した。</summary>
    Error,

    /// <summary>実行していない。</summary>
    Skipped,
}

/// <summary><see cref="ToolStatus"/> の表示の言葉。人にもモデルにも同じ言葉を使う。</summary>
public static class ToolStatusText
{
    /// <summary>区分の言葉。未知の値は「未実行」にする（実行していないものを完了と呼ばない）。</summary>
    public static string Label(ToolStatus status) => status switch
    {
        ToolStatus.Ok => "完了",
        ToolStatus.Warning => "完了・注意",
        ToolStatus.Skipped => "未実行",
        ToolStatus.Error => "エラー",
        _ => "未実行",
    };
}
