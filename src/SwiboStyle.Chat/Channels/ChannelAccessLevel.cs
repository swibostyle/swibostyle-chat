namespace SwiboStyle.Chat.Channels;

/// <summary>チャンネルへの付与の強さ。強いほうが弱いほうを含む。</summary>
public enum ChannelAccessLevel
{
    /// <summary>読める。</summary>
    Read = 1,

    /// <summary>読めて、書ける。</summary>
    Write = 2,
}
