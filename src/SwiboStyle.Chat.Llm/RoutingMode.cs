namespace SwiboStyle.Chat.Llm;

/// <summary>どのモデルを選ぶかのモード。</summary>
public enum RoutingMode
{
    /// <summary>通常。ロード済みのモデルが選んだモデルより上ならそれを使う。未指定は最下位のモデル。</summary>
    Normal,

    /// <summary>優先。選んだモデルを押し通し、どのサーバでも使えなければ通常に移る。未指定は最良のモデル。</summary>
    Prefer,

    /// <summary>強制。優先と同じだが、通常に移らずにエラーにする。</summary>
    Force,
}
