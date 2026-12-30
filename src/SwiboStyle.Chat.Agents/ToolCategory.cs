namespace SwiboStyle.Chat.Agents;

/// <summary>道具の分類。呼び出し回数の上限を分ける軸。</summary>
public enum ToolCategory
{
    /// <summary>副作用の無い読み取り。</summary>
    Read,

    /// <summary>状態の書き込みや操作。</summary>
    Write,

    /// <summary>外部の API へのアクセス。</summary>
    External,

    /// <summary>ターンを終えるための道具。上限の対象にしない。</summary>
    Control,
}
