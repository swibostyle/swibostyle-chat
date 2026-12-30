namespace SwiboStyle.Chat.Llm;

/// <summary>作業の優先度。作業の種類ではなく、締め切りの意味で決める。</summary>
public enum WorkTier
{
    /// <summary>締め切りのある作業と緊急の作業。</summary>
    High = 0,

    /// <summary>通常の作業。</summary>
    Medium = 1,

    /// <summary>手が空いたときでよい背景の作業。</summary>
    Low = 2,
}
