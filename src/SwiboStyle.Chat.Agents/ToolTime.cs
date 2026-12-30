using System.Globalization;
using System.Text.RegularExpressions;

namespace SwiboStyle.Chat.Agents;

/// <summary>
/// 道具の時刻の引数を Unix 秒にする。相対（-2min、+1h、now）、絶対（日時、HH:mm、日付）、Unix 秒を受ける。
/// オフセットの無い値は、時計の地方時のオフセットで解釈する。
/// </summary>
public static partial class ToolTime
{
    [GeneratedRegex(@"^([+-])(\d+)\s*([A-Za-z]+)$")]
    private static partial Regex RelativeRegex();

    [GeneratedRegex(@"(Z|[+-]\d{2}:?\d{2})$")]
    private static partial Regex ExplicitOffsetRegex();

    [GeneratedRegex(@"\d{4}")]
    private static partial Regex HasYearRegex();

    /// <summary>時刻の文字列を Unix 秒にする。解釈できなければ null。</summary>
    public static long? ParseInstant(string? raw, TimeProvider clock)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        raw = raw.Trim();

        if (raw == "今" || raw.Equals("now", StringComparison.OrdinalIgnoreCase))
            return clock.GetUtcNow().ToUnixTimeSeconds();

        var rel = RelativeRegex().Match(raw);
        if (rel.Success && TryUnitSeconds(rel.Groups[3].Value, out var unit)
            && long.TryParse(rel.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
        {
            var sign = rel.Groups[1].Value == "-" ? -1 : 1;
            return clock.GetUtcNow().ToUnixTimeSeconds() + sign * n * unit;
        }

        if (long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var unix))
            return unix;

        if (TimeOnly.TryParseExact(raw, ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var tod))
        {
            var now = clock.GetLocalNow();
            return new DateTimeOffset(now.Year, now.Month, now.Day, tod.Hour, tod.Minute, 0, now.Offset).ToUnixTimeSeconds();
        }

        if (ExplicitOffsetRegex().IsMatch(raw)
            && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
            return dto.ToUnixTimeSeconds();

        // 年の無い日付は受けない。年が現在の年で補われ、年をまたぐと別の年になる。
        if (HasYearRegex().IsMatch(raw)
            && DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return new DateTimeOffset(dt, clock.GetLocalNow().Offset).ToUnixTimeSeconds();

        return null;
    }

    /// <summary>時刻だけ（HH:mm、H:mm）の指定か。</summary>
    public static bool IsClockTime(string? raw) =>
        !string.IsNullOrWhiteSpace(raw)
        && TimeOnly.TryParseExact(raw.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static bool TryUnitSeconds(string unit, out long seconds)
    {
        seconds = unit.ToLowerInvariant() switch
        {
            "s" or "sec" or "secs" or "second" or "seconds" => 1,
            "m" or "min" or "mins" or "minute" or "minutes" => 60,
            "h" or "hr" or "hrs" or "hour" or "hours" => 3600,
            "d" or "day" or "days" => 86400,
            _ => 0,
        };
        return seconds > 0;
    }
}
