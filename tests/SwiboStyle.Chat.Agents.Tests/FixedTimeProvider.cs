namespace SwiboStyle.Chat.Agents.Tests;

/// <summary>渡した瞬間で止まった時計。地方時は、渡した値のオフセットになる。</summary>
internal sealed class FixedTimeProvider : TimeProvider
{
    private readonly DateTimeOffset _now;

    public FixedTimeProvider(DateTimeOffset now)
    {
        _now = now;
        LocalTimeZone = TimeZoneInfo.CreateCustomTimeZone("fixed", now.Offset, "fixed", "fixed");
    }

    public FixedTimeProvider(long unixSeconds) : this(DateTimeOffset.FromUnixTimeSeconds(unixSeconds)) { }

    public override TimeZoneInfo LocalTimeZone { get; }

    public override DateTimeOffset GetUtcNow() => _now.ToUniversalTime();
}
