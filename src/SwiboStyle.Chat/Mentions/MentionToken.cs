namespace SwiboStyle.Chat.Mentions;

/// <summary>本文の中で見つかった一つのメンション。</summary>
/// <param name="Start">本文の中での <c>@</c> の位置。</param>
/// <param name="Length">先頭の <c>@</c> を含む長さ。</param>
/// <param name="Handle">ハンドル（書かれたとおりの綴り）。</param>
/// <param name="Instance">インスタンス名。同じインスタンスの参加者を指すときは <see langword="null"/>。</param>
public sealed record MentionToken(int Start, int Length, string Handle, string? Instance)
{
    /// <summary>インスタンス名で修飾されているか。</summary>
    public bool IsQualified => Instance is not null;
}
