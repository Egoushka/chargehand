using System.Globalization;
using System.Text;

namespace Chargehand.Modules.Pool.Api;

/// <summary>The short result of one job, worked out from its record and nothing else: a fact that was not recorded reads <see cref="Unknown"/>.</summary>
public sealed record JobCard(string Id, JobState State, string Ask, string Changed, string Gives, string See, string Test, string Seen, IReadOnlyList<string> Open, DateTimeOffset UpdatedAt)
{
    public const string Unknown = "unknown";

    public static JobCard Of(JobEnvelope job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var version = job.Fact(JobFact.Version);
        var check = JobMachine.Deciding(job.Checks, version);
        return new JobCard(job.Id, job.State,
            job.Fact(JobFact.AskWords) ?? Unknown,
            ChangedBy(job),
            job.Fact(JobFact.Gives) ?? Unknown,
            job.Fact(JobFact.See) ?? job.Checks.LastOrDefault(c => c.Ok && c.Url is not null && c.LiveVersion == version)?.Url ?? Unknown,
            job.Links.LastOrDefault(l => l.Kind == JobLink.Proof) is { } proof ? "proof of passing checks recorded: " + proof.Value : Unknown,
            check is null ? Unknown : Describe(check),
            OpenOf(job, version, check),
            job.UpdatedAt);
    }

    /// <summary>The card as plain text, one fact to a line; further lines of a value are indented.</summary>
    public string Text()
    {
        var text = new StringBuilder();
        Line(text, "Job " + Id, JobMachine.Label(State));
        Line(text, "Ask", Ask);
        Line(text, "Changed", Changed);
        Line(text, "Gives", Gives);
        Line(text, "See", See);
        Line(text, "Test", Test);
        Line(text, "Seen", Seen);
        if (Open.Count == 0)
            Line(text, "Open", "nothing recorded");
        else
        {
            text.Append("Open:\n");
            foreach (var point in Open)
                text.Append("  - ").Append(Indent(point, "    ")).Append('\n');
        }
        return text.ToString();
    }

    private static void Line(StringBuilder text, string name, string value) => text.Append(name).Append(": ").Append(Indent(value, "  ")).Append('\n');

    private static string Indent(string value, string by) => value.ReplaceLineEndings("\n").Replace("\n", "\n" + by, StringComparison.Ordinal);

    private static string Describe(JobCheck check) =>
        (check.Ok ? "" : "failed: ") + $"{check.What}: {check.How()} at {check.At.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)}, version {check.LiveVersion}";

    private static string ChangedBy(JobEnvelope job)
    {
        string Of(string kind) => string.Join(", ", job.Links.Where(l => l.Kind == kind).Select(l => l.Value));
        return Of(JobLink.PullRequest) is { Length: > 0 } pulls ? "pull request " + pulls
            : Of(JobLink.Branch) is { Length: > 0 } branches ? "branch " + branches
            : Unknown;
    }

    private static List<string> OpenOf(JobEnvelope job, string? version, JobCheck? check)
    {
        List<string> open = job.State switch
        {
            JobState.Seen => [],
            JobState.Queued or JobState.Running or JobState.WaitingEvent => ["the work has not ended"],
            JobState.Failed or JobState.Cancelled => [$"{JobMachine.Text(job.State)}: {job.Reason ?? Unknown}"],
            JobState.Finished => ["no proof is recorded"],
            JobState.Proved => ["no landing is recorded"],
            _ => [NotSeen(version, check)],
        };
        open.AddRange(job.Facts.Where(f => f.Kind == JobFact.OpenPoint).Select(f => f.Value));
        return open;
    }

    private static string NotSeen(string? version, JobCheck? check) =>
        version is null ? "not seen working: no live version is recorded"
        : check is null ? $"not seen working: no check of version {version} is recorded"
        : "not seen working: the latest check failed";
}
