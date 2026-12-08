using System.Globalization;
using System.Text.RegularExpressions;

namespace Chargehand.Modules.Sessions.Api;

/// <summary>When Codex's usage limit lifts, read from its failure text. The wording is the <c>UsageLimitReachedError</c> display in openai/codex at commit 342ed2d7056a53e9788f3badb9be21beb825b0d9
/// (<c>codex-rs/protocol/src/error.rs</c>, <c>format_retry_timestamp</c>): "... Try again at 3:04 PM." when the reset falls on the process's local day, else "... try again at Dec 9th, 2026 3:04 PM." with an ordinal day,
/// both in the local time of the process that printed them. The second form is a duration ("try again in 2 days 3 hours", "in 1m30s"): that source has no such text, but the model API's own rate-limit errors
/// ("Please try again in 6m0s") reach the same failure message, so it is read too.</summary>
internal static partial class CodexUsageLimit
{
    /// <param name="zone">The time zone the text's clock times are in: the one of the process that wrote them.</param>
    public static DateTimeOffset? ResetsAt(string? text, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        if (Absolute().Match(text) is { Success: true } a)
            return Clock(a, now, zone);
        if (Relative().Match(text) is { Success: true } r)
        {
            var span = Duration(r.Groups[1].Value);
            return span > TimeSpan.Zero ? now + span : null;
        }
        return null;
    }

    private static DateTimeOffset? Clock(Match match, DateTimeOffset now, TimeZoneInfo zone)
    {
        var localNow = TimeZoneInfo.ConvertTime(now, zone);
        var date = localNow.Date;
        if (match.Groups["month"].Success)
        {
            if (!DateTime.TryParseExact($"{match.Groups["month"].Value} {match.Groups["day"].Value} {match.Groups["year"].Value}", "MMM d yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                return null;
        }
        if (!DateTime.TryParseExact($"{match.Groups["time"].Value}", "h:mm tt", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return null;
        var local = DateTime.SpecifyKind(date.Date + time.TimeOfDay, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    private static TimeSpan Duration(string text)
    {
        var total = TimeSpan.Zero;
        foreach (Match part in Part().Matches(text))
        {
            if (!double.TryParse(part.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
                continue;
            total += char.ToLowerInvariant(part.Groups[2].Value[0]) switch
            {
                'd' => TimeSpan.FromDays(n),
                'h' => TimeSpan.FromHours(n),
                'm' => part.Groups[2].Value.Equals("ms", StringComparison.OrdinalIgnoreCase) ? TimeSpan.FromMilliseconds(n) : TimeSpan.FromMinutes(n),
                _ => TimeSpan.FromSeconds(n),
            };
        }
        return total;
    }

    [GeneratedRegex(@"try again at (?:(?<month>[A-Za-z]{3}) (?<day>\d{1,2})(?:st|nd|rd|th), (?<year>\d{4}) )?(?<time>\d{1,2}:\d{2} [AP]M)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Absolute();

    [GeneratedRegex(@"try again in ((?:\d+(?:\.\d+)?\s*(?:days?|d|hours?|hrs?|h|minutes?|mins?|ms|m|seconds?|secs?|s)(?![a-z])[\s,]*(?:and\s+)?)+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Relative();

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*(days?|d|hours?|hrs?|h|minutes?|mins?|ms|m|seconds?|secs?|s)(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Part();
}
