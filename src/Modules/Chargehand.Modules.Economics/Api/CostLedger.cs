using System.Globalization;
using System.Text.RegularExpressions;
using Chargehand.Contracts;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Modules.Economics.Api;

/// <summary>One run with the labels a cost question needs (slice 1 of the modernize-spend spec). Each label is a value, <c>UNKNOWN</c> (the record cannot tell) or <c>not_applicable</c> (it does not apply by nature).</summary>
/// <param name="FreeRoute"><c>free</c>, <c>free-failed</c>, <c>free-first-off</c> or <c>paid</c> (free-first was on and offered nothing).</param>
public sealed record LedgerRow(string RunId, string TaskClass, string Issue, string Pr, string Outcome, string FreeRoute, string Pool, string Model, decimal Usd, bool Driven, DateTimeOffset Finished);

/// <param name="Usd">Every run of the issue's pull requests (their reviews included), merged or not.</param>
public sealed record IssueCost(string Issue, decimal Usd, int Runs);

public sealed record ClassModelCost(string TaskClass, string Model, int Runs, decimal Usd);

/// <summary><c>cost-ledger/v1</c>: what <c>chargehand cost report --since</c> prints. Fields that count labels are keyed by label name (<c>issue</c>, <c>pr</c>, <c>task_class</c>, <c>outcome</c>).</summary>
/// <param name="Unknown">Per label, the runs whose record cannot tell it; any entry fails the command (A1).</param>
/// <param name="NotApplicable">Per label, the runs it does not apply to by nature.</param>
/// <param name="UsdPerMergedIssue">Spend on issues with a merged pull request over those issues; null when none merged.</param>
/// <param name="ReviewsPerMergedPr">Review runs over the distinct merged pull requests they were sent; null when none.</param>
/// <param name="FreeRoutes">How each run was routed (<see cref="LedgerRow.FreeRoute"/>) and how many runs took it.</param>
/// <param name="FreeShare">Runs that ran on a free model over all runs that are not edits; null when there are none.</param>
/// <param name="UsdByDay">Spend per day of finish: a spike shows as one large day.</param>
/// <param name="UsdByPool">Spend per budget-router pool; <c>UNKNOWN</c> where the run recorded none, so where it was billed is read off the gateway.</param>
public sealed record CostLedgerReport(string ContractVersion, DateTimeOffset GeneratedAt, DateTimeOffset Since, IReadOnlyList<LedgerRow> Rows, IReadOnlyDictionary<string, int> Unknown,
    IReadOnlyDictionary<string, int> NotApplicable, IReadOnlyList<IssueCost> Issues, decimal? UsdPerMergedIssue, decimal? ReviewsPerMergedPr, IReadOnlyList<ClassModelCost> ByClassModel,
    decimal DrivenUsd, IReadOnlyDictionary<string, int> FreeRoutes, decimal? FreeShare, IReadOnlyDictionary<string, decimal> UsdByDay, IReadOnlyDictionary<string, decimal> UsdByPool,
    IReadOnlyList<string> NotRecorded);

/// <summary>Labels each finished top-level run from the run log and the pull request states, then answers the cost questions of the spec. Pure apart from the state lookups.</summary>
public static partial class CostLedgerBuilder
{
    public const string Contract = "cost-ledger/v1";
    public const string UnknownValue = "UNKNOWN";
    public const string NotApplicable = "not_applicable";

    private static readonly IReadOnlyList<string> NotRecordedNotes =
    [
        "A run's issue is read from the issue URL among its inputs; a run whose caller did not send one is UNKNOWN until the producer stamps it.",
        "A review is placed on an issue through the pull request an edit run opened; a review of any other pull request is not_applicable for the issue.",
        "The cost is the run's own list price; billed spend is read off the gateway, and a run records no pool unless the budget router is on.",
    ];

    public static int ExitCode(CostLedgerReport report) => report.Unknown.Count == 0 ? 0 : 1;

    public static async Task<CostLedgerReport> BuildAsync(RunLogData data, IPullRequestStates states, DateTimeOffset now, DateTimeOffset since, CancellationToken ct)
    {
        var starts = data.Starts.GroupBy(s => s.RunId).ToDictionary(g => g.Key, g => g.Last());
        var finished = data.Runs.GroupBy(r => r.RunId).Select(g => g.Last()).Where(r => !starts.TryGetValue(r.RunId, out var s) || s.ParentRunId is null).OrderBy(r => r.Finished).ToList();
        var known = finished.Where(r => starts.ContainsKey(r.RunId)).Select(r => (Start: starts[r.RunId], Run: r)).ToList();

        var pulls = known.ToDictionary(r => r.Run.RunId, r => RunPullRequests.Parts(r.Start, r.Run).Select(p => p.Pull).OfType<PullRequestKey>().Distinct().ToList());
        var window = finished.Where(r => r.Finished >= since).ToList();
        var state = new Dictionary<PullRequestKey, PullRequestState>();
        foreach (var pull in known.Where(r => r.Run.Finished >= since || TaskClass(r.Run, r.Start) == "edit").SelectMany(r => pulls[r.Run.RunId]).Distinct())
            state[pull] = await states.StateOfAsync(pull, ct).ConfigureAwait(false);

        // An issue is found through the pull request an edit run opened, even when that run finished before the window.
        var issueOfPull = new Dictionary<PullRequestKey, string>();
        foreach (var (start, run) in known.Where(r => TaskClass(r.Run, r.Start) == "edit"))
            if (IssueOf(start) is { } issue)
                foreach (var pull in pulls[run.RunId])
                    issueOfPull.TryAdd(pull, issue);

        var rows = window.Select(run => starts.TryGetValue(run.RunId, out var start) ? Label(start, run, pulls[run.RunId], state, issueOfPull) : NoStart(run)).ToList();
        return Summarise(rows, now, since);
    }

    /// <summary>A finished run whose start record is gone (a rotated or truncated log): its spend counts, its labels are UNKNOWN.</summary>
    private static LedgerRow NoStart(RunRecord run) =>
        new(run.RunId, UnknownValue, UnknownValue, UnknownValue, UnknownValue, FreeRoute(run), run.Route?.Pool ?? UnknownValue, run.Route?.Model ?? "unrecorded", run.Result.Usage.Usd ?? 0, false, run.Finished);

    private static LedgerRow Label(StartRecord start, RunRecord run, List<PullRequestKey> pulls, Dictionary<PullRequestKey, PullRequestState> state, Dictionary<PullRequestKey, string> issueOfPull)
    {
        var cls = TaskClass(run, start);
        var failed = run.Result.Status == ResultStatus.Failed;
        var outcome = pulls.Count > 0 ? PullOutcome(pulls.Select(p => state[p]).ToList()) : run.Result.Status.ToString().ToLowerInvariant();
        var model = run.Attempts?.LastOrDefault(a => !a.Free)?.Model ?? run.Route?.Model ?? "unrecorded";
        var driven = start.Request.Driven is not null || run.Result.Artifacts.Any(a => a.Kind == "driven-batch");
        return new LedgerRow(run.RunId, cls, IssueLabel(cls, start, pulls, failed, issueOfPull), PrLabel(cls, pulls, failed), outcome, FreeRoute(run), run.Route?.Pool ?? UnknownValue, model,
            run.Result.Usage.Usd ?? 0, driven, run.Finished);
    }

    private static string PrLabel(string cls, List<PullRequestKey> pulls, bool failed)
    {
        if (cls is not ("edit" or "review"))
            return NotApplicable;
        return pulls.Count > 0 ? string.Join(",", pulls.Select(Name)) : cls == "edit" && failed ? NotApplicable : UnknownValue;
    }

    private static string IssueLabel(string cls, StartRecord start, List<PullRequestKey> pulls, bool failed, Dictionary<PullRequestKey, string> issueOfPull)
    {
        if (cls == "edit")
            return IssueOf(start) ?? (failed && pulls.Count == 0 ? NotApplicable : UnknownValue);
        return cls == "review" ? pulls.Select(p => issueOfPull.GetValueOrDefault(p)).FirstOrDefault(i => i is not null) ?? NotApplicable : NotApplicable;
    }

    internal static string TaskClass(RunRecord run, StartRecord start)
    {
        if (start.Request.Driven is not null || run.Preset == "driven" || run.Result.Artifacts.Any(a => a.Kind is "pull-request" or "driven-batch"))
            return "edit";
        return run.Preset switch
        {
            "" => UnknownValue,
            "review" => "review",
            "design" or "split" => "plan",
            _ => "ask",
        };
    }

    private static string PullOutcome(List<PullRequestState> states) =>
        states.Contains(PullRequestState.Unknown) ? UnknownValue
        : states.All(s => s == PullRequestState.Merged) ? "merged"
        : states.Contains(PullRequestState.Open) ? "open" : "closed";

    private static string? IssueOf(StartRecord start)
    {
        var issues = (start.Request.Inputs ?? []).Select(i => i.SourceUrl is { } url ? IssueUrl().Match(url) : null).Where(m => m is { Success: true })
            .Select(m => $"{m!.Groups["o"].Value}/{m.Groups["r"].Value}#{m.Groups["n"].Value}").Distinct().ToList();
        return issues.Count == 1 ? issues[0] : null;   // two issues in one run cannot be told apart per pull request
    }

    private static string Name(PullRequestKey pull) => $"{pull.Remote.Owner}/{pull.Remote.Name}#{pull.Number.ToString(CultureInfo.InvariantCulture)}";

    private static string FreeRoute(RunRecord run) =>
        run.Attempts is { Count: > 0 } a ? a.Any(x => x.Free && x.Outcome == "completed") ? "free" : a.Any(x => x.Free) ? "free-failed" : "paid"
        : run.FreeFirst is null ? "free-first-off" : "paid";

    private static CostLedgerReport Summarise(List<LedgerRow> rows, DateTimeOffset now, DateTimeOffset since)
    {
        var unknown = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var notApplicable = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in rows)
            foreach (var (label, value) in new[] { ("issue", r.Issue), ("pr", r.Pr), ("task_class", r.TaskClass), ("outcome", r.Outcome) })
                Count(value == UnknownValue ? unknown : value == NotApplicable ? notApplicable : null, label);

        var mergedIssues = rows.Where(r => r.Outcome == "merged" && r.Issue is not (UnknownValue or NotApplicable)).Select(r => r.Issue).Distinct().ToList();
        var issues = mergedIssues.Select(i => rows.Where(r => r.Issue == i).ToList()).Select(g => new IssueCost(g[0].Issue, g.Sum(r => r.Usd), g.Count)).ToList();
        var reviews = rows.Where(r => r.TaskClass == "review" && r.Outcome == "merged").ToList();
        var mergedPulls = rows.Where(r => r.TaskClass is "edit" or "review" && r.Outcome == "merged").SelectMany(r => r.Pr.Split(',')).Distinct().Count();
        var nonEdit = rows.Where(r => r.TaskClass != "edit").ToList();

        return new CostLedgerReport(Contract, now, since, rows, unknown, notApplicable, issues, issues.Count == 0 ? null : issues.Sum(i => i.Usd) / issues.Count,
            reviews.Count == 0 ? null : (decimal)reviews.Count / mergedPulls,
            [.. rows.GroupBy(r => (r.TaskClass, r.Model)).Select(g => new ClassModelCost(g.Key.TaskClass, g.Key.Model, g.Count(), g.Sum(r => r.Usd))).OrderBy(c => c.TaskClass).ThenBy(c => c.Model)],
            rows.Where(r => r.Driven).Sum(r => r.Usd), rows.GroupBy(r => r.FreeRoute).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
            nonEdit.Count == 0 ? null : (decimal)nonEdit.Count(r => r.FreeRoute == "free") / nonEdit.Count,
            rows.GroupBy(r => r.Finished.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Sum(r => r.Usd)),
            rows.GroupBy(r => r.Pool).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Sum(r => r.Usd)), NotRecordedNotes);

        void Count(SortedDictionary<string, int>? into, string label)
        {
            if (into is not null)
                into[label] = into.GetValueOrDefault(label) + 1;
        }
    }

    [GeneratedRegex(@"^https://github\.com/(?<o>[A-Za-z0-9_.-]+)/(?<r>[A-Za-z0-9_.-]+)/issues/(?<n>\d{1,9})(?:[/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex IssueUrl();
}
