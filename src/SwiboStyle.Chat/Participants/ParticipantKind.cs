namespace SwiboStyle.Chat.Participants;

/// <summary>参加者の素性。</summary>
public enum ParticipantKind
{
    /// <summary>人。</summary>
    Human,

    /// <summary>インスタンスの中で動く LLM のエージェント。</summary>
    Agent,

    /// <summary>インスタンスの外で動き、MCP などで繋いでくるエージェント。</summary>
    External,

    /// <summary>通知などを出すシステム自身。</summary>
    System,
}
