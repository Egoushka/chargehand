using System.Text.RegularExpressions;
using Chargehand.Kernel;

namespace Chargehand.Modules.Pool.Api;

/// <summary>Where a job is (ADR 0113). The first three follow the job's current pool item; the rest say how the work ended and what evidence is recorded for it.</summary>
public enum JobState
{
    Queued,
    Running,
    /// <summary>The current item waits on an event (ADR 0106); no worker holds it.</summary>
    WaitingEvent,
    /// <summary>The work ended without a failure and no proof is recorded: an end, not a success.</summary>
    Finished,
    /// <summary>Finished, and a proof digest is recorded.</summary>
    Proved,
    /// <summary>Proved, and the landing that put the change on the base branch is recorded.</summary>
    Landed,
    Failed,
    Cancelled,
    /// <summary>Landed, and the result was seen working at the job's live version. Worked out from the recorded checks on every read, never stored.</summary>
    Seen,
}

/// <summary>What a job's state is worked out from: its current item and which evidence is recorded.</summary>
/// <param name="Failed">The item is done with a reason that says it failed.</param>
public sealed record JobFacts(PoolStatus Item, bool Failed = false, bool Proof = false, bool Landing = false);

/// <summary>The job's state machine: one step at a time, so the journal holds every state a job passed through.</summary>
public static class JobMachine
{
    /// <summary>The next state the facts call for, or null when the job stays where it is. Applied until null, it ends: an open state settles on the item's, and the rest only move forward.</summary>
    public static JobState? Next(JobState state, JobFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return state switch
        {
            JobState.Landed or JobState.Failed or JobState.Cancelled or JobState.Seen => null,
            JobState.Finished => facts.Proof ? JobState.Proved : null,
            JobState.Proved => facts.Landing ? JobState.Landed : null,
            _ => OfItem(facts) is var target && target == state ? null : target,
        };
    }

    /// <summary>Whether a pool reason says the item failed: the starter writes <c>failed: …</c>.</summary>
    public static bool IsFailure(string? reason) => reason is not null && (reason == "failed" || reason.StartsWith("failed:", StringComparison.Ordinal));

    /// <summary>The name of a state in the store, the events and <c>job/v1</c>.</summary>
    public static string Text(JobState state) => state switch
    {
        JobState.Queued => "queued",
        JobState.Running => "running",
        JobState.WaitingEvent => "waiting_event",
        JobState.Finished => "finished",
        JobState.Proved => "proved",
        JobState.Landed => "landed",
        JobState.Failed => "failed",
        JobState.Cancelled => "cancelled",
        JobState.Seen => "seen",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    /// <summary>The state as a person reads it: a landed job that is not seen says so.</summary>
    public static string Label(JobState state) => state == JobState.Landed ? "landed, not seen" : Text(state);

    /// <summary>The check that says whether the result works at <paramref name="version"/> now: the latest one that passed for that version or failed for any, so a pass for another
    /// version counts for nothing and a later failure always reopens. Null when there is none, or no version is recorded.</summary>
    public static JobCheck? Deciding(IReadOnlyList<JobCheck> checks, string? version) =>
        version is null ? null : checks.LastOrDefault(c => !c.Ok || c.LiveVersion == version);

    internal static JobState Parse(string text) =>
        Enum.GetValues<JobState>().Where(s => Text(s) == text).Select(s => (JobState?)s).FirstOrDefault() ?? throw new InvalidOperationException($"unknown job state '{text}'");

    private static JobState OfItem(JobFacts facts) => facts.Item switch
    {
        PoolStatus.Queued => JobState.Queued,
        PoolStatus.Claimed => JobState.Running,
        PoolStatus.Waiting => JobState.WaitingEvent,
        PoolStatus.Cancelled => JobState.Cancelled,
        _ => facts.Failed ? JobState.Failed : JobState.Finished,
    };
}

/// <summary>One thing a job is tied to.</summary>
/// <param name="Kind">One of the constants here.</param>
/// <param name="Value">The thing's own id; a reference, never content.</param>
public sealed partial record JobLink(string Kind, string Value, DateTimeOffset? At = null)
{
    /// <summary>A pool item of the job: the first one, then each continuation. Written by the pool only.</summary>
    public const string Item = "item";

    /// <summary>A pool worker that held an item of the job. Written by the pool only.</summary>
    public const string Worker = "worker";

    public const string Run = "run";
    public const string Session = "session";
    public const string Worktree = "worktree";
    public const string Branch = "branch";

    /// <summary><c>owner/name#number</c>.</summary>
    public const string PullRequest = "pull_request";

    /// <summary>The digest of the signed result or verdict that shows the checks passed: <c>sha256:</c> and 64 hex digits.</summary>
    public const string Proof = "proof";

    /// <summary>The landing's id (ADR 0102).</summary>
    public const string Landing = "landing";

    // derive: link values are ids or references (paths, branch names, pull request refs) on one short line; 500 keeps them bounded.
    public const int MaxValue = 500;

    private static readonly string[] Callers = [Run, Session, Worktree, Branch, PullRequest, Proof, Landing];

    /// <summary>Why a caller may not record this link, or null. Messages name the field, never its value.</summary>
    public PoolRefusal? Validate()
    {
        if (!Callers.Contains(Kind, StringComparer.Ordinal))
            return Invalid("kind must be one of " + string.Join(", ", Callers));
        if (string.IsNullOrEmpty(Value) || Value.Length > MaxValue || Value.Trim() != Value || Value.Any(char.IsControl))
            return Invalid($"value must be 1 to {MaxValue} characters on one line without surrounding spaces");
        if (Kind == Proof && !Digest().IsMatch(Value))
            return Invalid("a proof is sha256: and 64 lower-case hex digits");
        if (Kind == PullRequest && !PullRequestRef().IsMatch(Value))
            return Invalid("a pull_request is owner/name#number");
        return DiffScan.ScanText(Value, []) is { Count: > 0 } kinds
            ? new PoolRefusal(422, "secret", $"value is credential-shaped ({string.Join(", ", kinds)})")
            : null;
    }

    private static PoolRefusal Invalid(string message) => new(400, "invalid", message);

    [GeneratedRegex(@"\Asha256:[0-9a-f]{64}\z")]
    private static partial Regex Digest();

    [GeneratedRegex(@"\A[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+#[1-9][0-9]*\z")]
    private static partial Regex PullRequestRef();
}

/// <summary>One ask's record from the door to its evidence (ADR 0113, <c>schemas/job/v1</c>).</summary>
/// <param name="Id">Stable for the life of the ask: continuations and new workers keep it.</param>
/// <param name="Source">Which producer brought the ask (<see cref="PoolItem.Source"/> of its first item).</param>
/// <param name="Ask">The producer's reference to the ask (a message, a board row, <c>owner/name#issue</c>); null when it gave none.</param>
/// <param name="Goal">The title the ask was enqueued with.</param>
/// <param name="Acceptance">What decides that the ask is met; null when the producer gave none.</param>
/// <param name="Reason">The current item's reason: the check that holds it, or why it ended.</param>
public sealed record JobEnvelope(string Id, string Source, string? Ask, string Repository, string Goal, string? Acceptance, JobState State, string? Reason,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, IReadOnlyList<JobLink> Links)
{
    /// <summary>What was recorded about the job in words and links, oldest first.</summary>
    public IReadOnlyList<JobFact> Facts { get; init; } = [];

    /// <summary>The evidence that the result works or does not, oldest first.</summary>
    public IReadOnlyList<JobCheck> Checks { get; init; } = [];

    /// <summary>The latest recorded value of a fact, or null.</summary>
    public string? Fact(string kind) => Facts.LastOrDefault(f => f.Kind == kind)?.Value;
}

/// <summary>One state change, written in the transaction that made it.</summary>
/// <param name="From">Null for the job's creation.</param>
/// <param name="Item">The job's current item at that time.</param>
public sealed record JobEvent(long Seq, string Job, JobState? From, JobState To, string Item, DateTimeOffset At);
