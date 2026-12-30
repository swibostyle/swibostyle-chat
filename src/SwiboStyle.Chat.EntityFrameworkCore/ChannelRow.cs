namespace SwiboStyle.Chat.EntityFrameworkCore;

/// <summary>チャンネルの表の行。</summary>
public class ChannelRow
{
    /// <summary>ID。</summary>
    public required Guid Id { get; set; }

    /// <summary>名前。</summary>
    public required string Name { get; set; }
}
