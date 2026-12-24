using System.Globalization;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Modules.Economics.Api;

/// <summary>One day's dollars and subscription share for one model under one account (slice 1 of the subscription-dollars-and-stats spec): what an API key was billed
/// (ADR 0082, credential-gated), every one of this model's calls at the price table regardless of who paid, and how many points of the subscription's seven-day and
/// five-hour windows this model's own calls added that day (ADR 0098, 0100) — not the account's whole-window share, which can be larger when other models also ran
/// on the same window that day. Null on a window share: no call in this row ran on a subscription credential with a reading.</summary>
public sealed record StatsRow(string Date, string Model, string Account, decimal BilledUsd, decimal UsdAtApiPrice, decimal? SevenDaySharePts, decimal? FiveHourSharePts);

/// <summary><c>stats/v1</c>: billed dollars, price-table dollars and subscription share per day, model and account, read straight from the run log's calls
/// (<c>chargehand stats report --since &lt;time&gt;</c>). A call whose run has no start record (a rotated or truncated log) counts under <see cref="StatsReportBuilder.UnknownAccount"/>,
/// not silently dropped. Dates are the UTC day of the call's own start, not the run's finish, so a run that spans midnight splits across two rows.</summary>
public sealed record StatsReport(string ContractVersion, DateTimeOffset GeneratedAt, DateTimeOffset Since, IReadOnlyList<StatsRow> Rows, IReadOnlyList<string> NotRecorded);

/// <summary>Groups the run log's calls by day, model and account and sums each group's dollars and subscription share. Pure over <see cref="RunLogData"/>.</summary>
public static class StatsReportBuilder
{
    public const string Contract = "stats/v1";

    /// <summary>A call with no actor on its run's start record is the owner's own run, not an unknown one.</summary>
    public const string OwnerAccount = "owner";

    /// <summary>A call whose run has no start record at all: the log was rotated or truncated, so the account cannot be read.</summary>
    public const string UnknownAccount = "UNKNOWN";

    private static readonly IReadOnlyList<string> NotRecordedNotes =
    [
        "A call under a batch's child task counts under the account that started that task, the same account as the batch (ADR 0050).",
        "The subscription share on a row is the share this row's own calls added to the account's window that day; the account's whole-window share that day can be larger when other models also ran on it.",
        "A call whose run has no start record (a rotated or truncated log) counts under the UNKNOWN account; its dollars are not dropped.",
    ];

    public static StatsReport Build(RunLogData data, DateTimeOffset now, DateTimeOffset since)
    {
        var actorOf = data.Starts.GroupBy(s => s.RunId).ToDictionary(g => g.Key, g => g.Last().Actor ?? OwnerAccount);
        var rows = data.Calls.Where(c => c.Started >= since)
            .GroupBy(c => (Date: c.Started.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), c.Model, Account: actorOf.GetValueOrDefault(c.RunId, UnknownAccount)))
            .Select(g => ToRow(g.Key, [.. g]))
            .OrderBy(r => r.Date, StringComparer.Ordinal).ThenBy(r => r.Account, StringComparer.Ordinal).ThenBy(r => r.Model, StringComparer.Ordinal).ToList();
        return new(Contract, now, since, rows, NotRecordedNotes);
    }

    private static StatsRow ToRow((string Date, string Model, string Account) key, List<CallRecord> calls)
    {
        var billed = calls.Where(c => CredentialKind.Billed(c.Credential)).Sum(c => c.Usd ?? 0);
        var atApiPrice = calls.Sum(c => c.Usd ?? 0);
        var readings = calls.Where(c => c.Credential == CredentialKind.Subscription && c.SubscriptionUsage is not null)
            .Select(c => new SubscriptionReading(c.Started, c.SubscriptionUsage!)).ToList();
        return new(key.Date, key.Model, key.Account, billed, atApiPrice,
            SubscriptionShare.UsedPoints(readings, u => u.SevenDay), SubscriptionShare.UsedPoints(readings, u => u.FiveHour));
    }
}
