namespace Chargehand.Modules.Landing.Api;

/// <summary>A change to land: <paramref name="Head"/> is a commit already in the service's store (the client pushed <c>refs/landing/&lt;id&gt;</c>), cut
/// from any older state of the repository's main. The service merges it onto its own main; the submitter never rebases.</summary>
/// <param name="Incident">The change is the fix for an open incident: it goes to the head of the repository's queue.</param>
/// <param name="IsRevert">An undo: it also goes to the head of the queue.</param>
/// <param name="BoardItemId">The board item id that triggered this landing, if any. When set, the service posts the landing status to this board item.</param>
/// <param name="Derive">Commands that regenerate files derived from what the change touched, run on the merged commit before the scan and the checks
/// (<c>{base}</c> is the service main before the landing). What they commit lands with the change; nothing new means nothing lands extra.</param>
public sealed record LandSubmission(string Repo, string Id, string Head, IReadOnlyList<LandingCheck> Checks, bool Incident = false, bool IsRevert = false, string? BoardItemId = null,
    IReadOnlyList<LandingCheck>? Derive = null)
{
    /// <summary>The change is build, release, landing or deploy machinery that other changes wait for: it goes ahead of ordinary changes and behind an
    /// incident fix or a revert. The client may set <see cref="Incident"/> beside it, for a service that does not know this field yet.</summary>
    public bool Machinery { get; init; }

    /// <summary>Where it stands in its repository's queue: the lower rank goes first, equal ranks in the order they came.</summary>
    internal int Rank => IsRevert ? 0 : Machinery ? 1 : Incident ? 0 : 2;

    /// <summary>An incident with no checks of its own that is not machinery: it lands in the repository's forced lane, beside whatever is being checked,
    /// instead of waiting behind it. Read from the submission as it was sent, before the repository's required checks are added.</summary>
    internal bool Forced => Incident && !Machinery && Checks.Count == 0;

    /// <summary>The commit statuses GitHub's rules ask for on main (<c>Id</c> is the context, <c>Command</c> its description). They are posted for the
    /// landed commit only after the checks passed on it, with nothing excluded; empty for a repository whose main has no such rule.</summary>
    public IReadOnlyList<LandingCheck> Statuses { get; init; } = [];
}

/// <summary>Posts passing commit statuses for a commit GitHub already has. Throws when one was not accepted.</summary>
public interface ILandingStatuses
{
    Task PostAsync(string repo, string commit, IReadOnlyList<LandingCheck> statuses, CancellationToken ct);
}

public enum LandOutcome { Landed, Rejected, Held }

/// <summary>The one verdict of a landing. <see cref="Reason"/> is <c>landed</c>, <c>already-landed</c> (the change is already in main), <c>conflict</c>
/// (<see cref="Files"/> and <see cref="OtherChange"/> name the real overlap), <c>red</c> (<see cref="FailedTests"/> and <see cref="Detail"/> hold the output tail),
/// <c>scan</c> (a secret or private term; <see cref="Files"/> are the paths, never the text), <c>invalid</c>, or, for a held landing, <c>infra</c>,
/// <c>could-not-test</c> (no declared check came to a result), <c>diverged</c> or <c>error</c>: the change is fine, the service could not decide.</summary>
/// <param name="Excluded">Failing tests that were already red on main and did not count against this change.</param>
/// <param name="Mirror"><c>pushed</c> (on GitHub; the only landed state with a mirror), <c>not-pushed</c> (GitHub refused or did not answer, so nothing
/// landed) or <c>none</c> (the repository has no mirror, or the verdict did not reach a push).</param>
public sealed record LandResult(
    string Id,
    LandOutcome Outcome,
    string Reason,
    string? Commit,
    IReadOnlyList<string> Files,
    string OtherChange,
    IReadOnlyList<string> FailedTests,
    IReadOnlyList<string> Excluded,
    string Detail,
    int TestRuns,
    string Mirror)
{
    /// <summary>The pre-landing main commit a landed change was applied to; null for verdicts that landed nothing. Consumers use it as
    /// the range base for all commits the landing added (including derive commits).</summary>
    public string? Base { get; init; }

    /// <summary>Whether the checks had at least one test to answer for, also when their verdict was reused for the same tree. False when none of them
    /// selected a test or the landing declared no check; null when not known. <see cref="TestRuns"/> counts checks and does not say this.</summary>
    public bool? TestsRan { get; init; }
}

/// <summary>Where a test that is red on main, and not touched by the change, is reported: one board item per distinct red test, filed once.</summary>
public interface IBaselineReporter
{
    Task FileAsync(string repo, string check, IReadOnlyList<string> failed, string mainCommit, CancellationToken ct);
}

/// <summary>Where a finished landing's status goes when its submission names a board item.</summary>
public interface ILandingBoardPoster
{
    Task PostAsync(string itemId, string text, CancellationToken ct);
}

/// <param name="Root">The service's directory: <c>repos/&lt;owner&gt;/&lt;name&gt;.git</c>, <c>ledger.jsonl</c>, <c>verdicts.jsonl</c>, <c>work/</c>. Keep it where a deploy does not wipe it.</param>
/// <param name="Literals">Credential values that must never appear in a landed change.</param>
/// <param name="Terms">Private terms that must never reach a remote.</param>
/// <param name="ProofStore">The proof record store (tcache/2), or null for the default <c>TCACHE_STORE</c> endpoint.</param>
/// <param name="ProofProver">The prover's attestation endpoint, or null for the default <c>TCACHE_PROVER</c> endpoint.</param>
/// <param name="ProofPinFile">Where the dispatcher's Ed25519 public key is pinned, or null for <c>~/.cache/tcache/pubkey</c>.</param>
public sealed record LandingOptions(
    string Root,
    string CommitterName = "chargehand-landing",
    string CommitterEmail = "chargehand-landing@users.noreply.github.com",
    IReadOnlyList<string>? Literals = null,
    IReadOnlyList<string>? Terms = null,
    string? ProofStore = null,
    string? ProofProver = null,
    string? ProofPinFile = null)
{
    /// <summary>Waits between retries of a push the network or GitHub did not answer. Three retries by default: a landing waits about a minute, then is held.</summary>
    public IReadOnlyList<TimeSpan>? MirrorRetryDelays { get; init; }

    /// <summary>Who posts the statuses a submission asks for. Without one, such a submission is held.</summary>
    public ILandingStatuses? Statuses { get; init; }

    /// <summary>Set: every check and derive step can write only its own folders, and only what was checked on the tree that lands is believed by a later
    /// run. Null: they run as the service does.</summary>
    public CheckConfinement? Confinement { get; init; }

    /// <summary>How many waiting changes of a repository are checked while the one in front still is. 0 checks one at a time.</summary>
    public int CheckAhead { get; init; }
}
