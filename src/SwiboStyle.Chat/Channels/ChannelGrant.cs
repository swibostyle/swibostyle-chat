namespace SwiboStyle.Chat.Channels;

/// <summary>「このチャンネルを、この相手に、この強さで」。</summary>
public sealed record ChannelGrant(Guid ChannelId, GrantTarget Target, ChannelAccessLevel Level);
