using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Forge.Api;
using Chargehand.Modules.Gateway.Api;
using Chargehand.Modules.Handover.Api;
using Chargehand.Modules.Journal.Api;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Modules.Oversight.Api;
using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;
using Chargehand.Modules.Tasks.Core;

namespace Chargehand.Modules.Tasks.Api;

/// <summary>What a session's run token is for: one repository at one commit, within the task's caps, until it expires.</summary>
public sealed record TaskGrant(string RunId, string RepositoryPath, string Commit, decimal? MaxUsd, long? MaxTokens, DateTimeOffset Expires, string? Worker = null);

public delegate string TaskTokenMinter(TaskGrant grant);

/// <param name="Repository">The request's repository; its commit is what a session's run token is limited to.</param>
/// <param name="SourcePath">chargehand's own checkout of that commit: the workspace's read-only source and the handover's scratch clone source.</param>
/// <param name="ModelEnvironment">The real model credential by environment name. It is the session container's environment only when <paramref name="GatewayKey"/> is null (the fallback
/// delivery, recorded as such on the batch result); always the list of values the handover scans for.</param>
/// <param name="GatewayKey">Set, the egress container exchanges run tokens (ADR 0039, decision 9): a session gets a token minted with this key and the model endpoint's address, and no real credential.</param>
/// <param name="McpUrl">The chargehand server's MCP address on the batch network; null: the session gets no research or review calls.</param>
/// <param name="ModelBaseUrl">The session's <c>ANTHROPIC_BASE_URL</c> when it reaches the model through a gateway; null: Anthropic directly.</param>
/// <param name="CallbackForwards">Some address the session uses is a forward on the egress container (plain HTTP), which must bypass the proxy.</param>
/// <param name="Otlp">Where the session's Claude Code exports its own logs and metrics; null: it exports nothing.</param>
/// <param name="Prices">A price table to use instead of the shared catalog (tests); null is the catalog (ADR 0110).</param>
/// <param name="UsageOnSpans">The profile's <c>telemetry.usage_on_spans</c> (ADR 0021).</param>
/// <param name="Governor">The profile's <c>driven.governor</c> (ADR 0045); null: no governor in the sessions.</param>
/// <param name="Integration">The profile's <c>driven.integrator</c> (ADR 0046): marks a finished task's pull request ready, merges it by policy and fixes failing CI; null: the draft is left alone.</param>
/// <param name="Shared">The batch's cache volumes and test services and the repository facts for the session's environment note (ADR 0048); null: the note has the image's facts only.</param>
/// <param name="Actor">The account that started the batch (ADR 0050); on the task's records and result.</param>
/// <param name="LocalOnly">The repository is local-only (ADR 0069): the hand-over, the integrator and the CI fixer each refuse to push or call the forge.</param>
/// <param name="Mise">ADR 0078: set when the profile says <c>driven.environment: "mise"</c>; an install helper runs before each session; null: none, as before.</param>
/// <param name="Identity">The integrator App's bot identity the pushed commits are by (issue 426); null: the session's own.</param>
/// <param name="Agent">ADR 0109: <c>codex</c> runs the session on Codex; null or <c>claude_code</c>: Claude Code, as before. A Codex session gets <paramref name="ModelEnvironment"/> as it is (the caller names the variable, <c>CODEX_API_KEY</c> for an API key) and none of the Claude variables.</param>
/// <param name="CodexHome">A host directory holding a <c>codex login</c> the runner allows (<c>--codex-homes</c>); mounted into a Codex session; null: no login, the API key serves.</param>
/// <param name="AgentVersion">The Codex version the profile pinned; the session refuses another (<c>CHARGEHAND_CODEX_VERSION</c>); null: no check.</param>
/// <param name="Remote">The remote as the forge names it, for the learning record's pull request (ADR 0045); null: the remote is not one a forge can be asked about.</param>
public sealed record TaskRunnerSettings(string BatchId, RunRequest Request, string Image, string SourcePath, string BaseCommit, string RemoteUrl, string BaseBranch,
    BatchNetworkInfo Network, string? McpUrl, DrivenPreset Preset, TaskLimits Limits, bool Priced, IReadOnlyDictionary<string, string> ModelEnvironment, PushCredential Push,
    string ScratchRoot, string Model, string ClaudeVersion, bool AllowLocalRemote = false, string? ModelBaseUrl = null, bool CallbackForwards = false, DrivenOtlpRoute? Otlp = null,
    IReadOnlyDictionary<string, ModelPrice>? Prices = null, bool UsageOnSpans = false, string? GatewayKey = null, DrivenGovernor? Governor = null, Integrator? Integration = null, SharedServicesPlan? Shared = null, string? Actor = null, RemoteRepository? Remote = null, bool LocalOnly = false, MiseSetup? Mise = null, CommitIdentity? Identity = null,
    string? Agent = null, string? CodexHome = null, string? AgentVersion = null);

/// <summary>What the install helper of ADR 0078 needs besides the batch's: the egress proxy's image, which its own network is given, and the network that egress joins to reach the toolchain hosts.</summary>
public sealed record MiseSetup(string EgressImage, string Outside = BatchNetwork.DefaultOutside);

/// <summary>Runs one task of a batch to its end (ADR 0039): a workspace at the pinned commit, a session container on the batch network, then the handover (chargehand's own
/// verification, the scan, the push, a draft pull request) and the task's own <c>result/v1</c> in the run log. A cancel signals the session and ends the task; it never reaches
/// the handover, so nothing is pushed. <paramref name="publish"/> gets the task's steps as events of the batch run: <c>container_started</c>, <c>session_progress</c> when the
/// session's tally changes, and the handover's <c>verify_finished</c>, <c>pushed</c> and <c>pr_opened</c>. With <paramref name="tasks"/> each change of the task's entry is an event in the journal (ADR 0061), and a task its
/// events show as begun is taken up where it stood after a server restart (ADR 0043). <paramref name="detaching"/> says the server is stopping rather than the run being cancelled: the session container is then left running for the next process.
/// A task with <see cref="ResolvedTask.Upstream"/> (ADR 0049) starts from the branches of the tasks it depends on: <paramref name="stacker"/> makes one branch of them, named for this task, and its bundle seeds
/// the first session. With a <paramref name="learning"/> store, a task that ends writes what it taught (ADR 0045). With <paramref name="records"/>, each session, its governor log, the pull request's checks and the CI fix
/// attempts are kept for the console (CHARGEHAND-214), and <paramref name="stops"/> holds how an operator stops the session the task waits on. <paramref name="results"/> (P4) builds, checks and signs the task's result. With <paramref name="steps"/>, each session start is a recorded step (ADR 0061), and a start a restart cut short is taken up under its own run id.
/// With a <paramref name="router"/> (ADR 0095, D-113) each session gets its model and pool from it, and a session that ends on its provider's refusal takes its pool out: the task goes on in a new session on the next pool,
/// seeded from the work so far. Without one every session runs on <see cref="TaskRunnerSettings.Model"/>.</summary>
public sealed partial class TaskRunner(IContainerEngine engine, IWorkspaceEngine workspace, ISessionVolumes volumes, IBranchHandover handover, IRunLog log, TaskTokenMinter mint,
    TaskRunnerSettings settings, ITaskResults results,
    TimeSpan? poll = null, TimeSpan? stopGrace = null, Action<RunStatus>? publish = null, TaskJournal? tasks = null, Func<bool>? detaching = null, IStackSeeder? stacker = null, ILearningStore? learning = null, IBranchSeeder? brancher = null,
    Func<string?, ISessionVolumes>? volumesOf = null, TimeSpan? outageGrace = null, DrivenJournal? steps = null, TaskRecordStore? records = null, SessionStops? stops = null, ISessionRouter? router = null) : ITaskRunner
{
    private static readonly TimeSpan DefaultPoll = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DefaultUsagePoll = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DefaultGrace = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WallClockSlack = TimeSpan.FromMinutes(5);

    /// <summary>How long an ended task's output volume (its bundle and handoff) is kept for a continuation: the sweep at a server start leaves it alone until then.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(7);

    /// <summary>How long a task waits for a runner that stops answering during a session (ADR 0058): a laptop that sleeps, a path that flaps. Past it the task fails and the session is swept later.</summary>
    public static readonly TimeSpan DefaultOutageGrace = TimeSpan.FromMinutes(10);

    /// <summary>The most memory (MiB) any session container of a task has used, by task id; tasks of a batch run at once on one runner instance.</summary>
    private readonly ConcurrentDictionary<string, int> _memoryPeaks = new();

    /// <summary>Wall seconds per phase by task id (issue #781), added up over the task's sessions.</summary>
    private readonly ConcurrentDictionary<string, PhaseSeconds> _phases = new();

    private sealed class PhaseSeconds
    {
        public double Clone, Restore, ModelTurns, Checks, Handover;
    }

    private PhaseSeconds PhasesOf(string taskId) => _phases.GetOrAdd(taskId, _ => new PhaseSeconds());

    private static double Since(long started) => Stopwatch.GetElapsedTime(started).TotalSeconds;

    private sealed record BestRun(string RunId, string OutDirectory, int Commits);


    /// <summary>One task's run: what the phases of <see cref="RunAsync"/> share, from the resume decision to the cleanup.</summary>
    private sealed class TaskRun
    {
        public TaskEntry? Resumed { get; init; }

        public bool Attach { get; init; }

        public required string RunId { get; set; }

        public required string Branch { get; init; }

        public DateTimeOffset Started { get; init; }

        public int MaxTurns { get; init; }

        public int MaxMinutes { get; init; }

        /// <summary>Sessions after the first (ADR 0044).</summary>
        public int Continuation { get; set; }

        /// <summary>The continuations this task may take: the profile's value, or what the learning records say paid off (<c>ContinuationHistory</c>), chosen once when the task starts.</summary>
        public int MaxContinuations { get; set; }

        /// <summary>The continuations that were a move to another pool after a provider's refusal, not a stall (ADR 0095, D-113): they are not counted against <c>MaxContinuations</c>.</summary>
        public int Reroutes { get; set; }

        /// <summary>The routes the sessions ran on, each once, with what the sessions on it cost.</summary>
        public List<RunRoute> Routes { get; } = [];

        /// <summary>The earlier sessions' usage added up.</summary>
        public SessionOutcome? Prior { get; set; }

        /// <summary>Each session's run id, the first one's first (the branch is named after it).</summary>
        public required List<string> Runs { get; init; }

        public BestRun? Best { get; set; }

        public Dictionary<string, string?> Containers { get; } = [];

        public required string OutDirectory { get; set; }

        public string? Seed { get; set; }

        public string Goal { get; set; } = "";

        public string StartDetail { get; set; } = "";

        public string? StartFailure { get; set; }

        public StackBase? Stack { get; set; }

        public BudgetChoice? Budget { get; set; }

        public List<GovernorDecision> Decisions { get; } = [];

        public string? LastHead { get; set; }

        /// <summary>The handover, once its branch is pushed: a failure after it still names the run, the branch and the pull request (issue #579).</summary>
        public HandoverOutcome? Pushed { get; set; }

        public string StackDirectory { get; set; } = "";

        public bool Ended { get; set; }

        /// <summary>The session that has begun and has no record yet: written when its outcome is read, or, if it is cut short, when the task ends.</summary>
        public (string RunId, DateTimeOffset Started, string Role)? Open { get; set; }

        public Activity? Span { get; set; }

        public string TraceId { get; set; } = "";

        public string Container { get; set; } = "";

        public DateTimeOffset SessionStarted { get; set; }

        public SessionOutcome Session { get; set; } = null!;

        public string? ReportJson { get; set; }

        public IReadOnlyList<TestsBundle>? BlindBundles { get; set; }

        public string? BlindSkipped { get; set; }

        public string? BlindFeedback { get; set; }

        public bool ForcePartial { get; set; }

        public SessionOutcome Total { get; set; } = null!;
    }

    public async Task<TaskOutcome> RunAsync(ResolvedTask task, IProgress<TaskUsage> progress, CancellationToken ct)
    {
        var entry = tasks?.Entry(task.Id);
        if (TaskResume.Decide(entry, new ResumeFacts()) is TakeUp { Kind: ResumeKind.Done, Outcome: { } done })
            return done;
        var run = await PrepareAsync(task, entry, ct);
        // A child of the batch's span: the task's result carries the batch's trace id, so it resolves in Langfuse.
        using var span = Telemetry.Source.StartActivity(DrivenTelemetry.TaskSpan);
        run.Span = span;
        run.TraceId = TraceOf(task, run.RunId, span);
        try
        {
            await SeedAsync(task, run, ct);
            if (await FirstSessionAsync(task, run, ct) is { } unplaced)
                return unplaced;
            while (true)
            {
                while (true)
                {
                    if (!await EndSessionAsync(task, run, progress, ct))
                        break;
                    if (!await ContinueAsync(task, run, ct))
                        break;
                }
                // A null end: blind tests failed and another session was started.
                if (await FinishAsync(task, run, progress, ct) is { } outcome)
                    return outcome;
            }
        }
        catch (TaskEndedException ended)
        {
            // Another writer ended the task while this run still wrote to it: the run stops, its containers go with the cleanup, and the batch keeps the end the journal has (issue #508).
            run.Ended = true;
            return ended.Outcome;
        }
        catch (Exception e)
        {
            Failed(task, run, e);
            if (e is OperationCanceledException || run.Pushed is null)
                throw;
            return FailedAfterPush(task, run, e);
        }
        finally
        {
            ReleaseBlind(task, run);
            await CleanUpAsync(task, run);
        }
    }

    private static string TraceOf(ResolvedTask task, string runId, Activity? span)
    {
        span?.SetTag("chargehand.run_id", runId);
        span?.SetTag("chargehand.run_name", RunNames.Of(runId));
        span?.SetTag("chargehand.task.id", task.Id);
        span?.SetTag("chargehand.task.ref", task.Ref);
        return span?.TraceId.ToHexString() ?? ActivityTraceId.CreateRandom().ToHexString();
    }

    /// <summary>The pull request is open: the batch result keeps the task's run and branch, so a review round or a CI fix can still find and continue it (issue #579).</summary>
    private TaskOutcome FailedAfterPush(ResolvedTask task, TaskRun run, Exception e)
    {
        var error = ChargehandException.ErrorOf(e);
        var spent = run.Total;
        return new TaskOutcome(task.Id, TaskState.Failed, run.RunId, error.Message, error.Code, settings.Priced ? spent?.CostUsd ?? 0 : 0,
            (spent?.InputTokens ?? 0) + (spent?.OutputTokens ?? 0), run.Pushed!.Branch, run.Pushed.PullRequest?.Url);
    }

    private void Failed(ResolvedTask task, TaskRun run, Exception e)
    {
        var span = run.Span;
        if (run.Open is { } cut && !Detaching)
            RecordCutShort(task, cut, e);
        span?.SetTag("chargehand.task.state", e is OperationCanceledException ? "cancelled" : "failed");
        span?.SetTag("chargehand.error.code", e is OperationCanceledException ? "cancelled" : JsonNamingPolicy.SnakeCaseLower.ConvertName(ChargehandException.ErrorOf(e).Code.ToString()));
        span?.SetStatus(ActivityStatusCode.Error);
    }

    private async Task CleanUpAsync(ResolvedTask task, TaskRun run)
    {
        DeleteQuietly(run.StackDirectory);
        foreach (var up in task.Upstream ?? [])
            DeleteQuietly(Path.Combine(settings.ScratchRoot, "out", up.RunId));
        // A server that is stopping leaves an unfinished task as it is: the next process takes it up (ADR 0043).
        if (run.Ended || !Detaching)
        {
            if (task.From is { } continued)
                foreach (var earlierRun in new[] { continued.LastRun, continued.Kept?.BundleRun }.OfType<string>())
                    DeleteQuietly(Path.Combine(settings.ScratchRoot, "out", earlierRun));
            // A start cancelled in flight can leave the container docker already made; the name is fixed, so remove it by name.
            run.Containers.TryAdd(run.RunId, null);
            foreach (var (runId, name) in run.Containers)
            {
                await RemoveSessionAsync(runId, name, CancellationToken.None);
                _routes.TryRemove(runId, out _);
                DeleteQuietly(Path.Combine(settings.ScratchRoot, "out", runId));
                DeleteQuietly(Path.Combine(settings.ScratchRoot, runId));
                // The last session's output volume and the one the handover read stay, as they always have; an earlier session's is no use once a later one has its bundle.
                if (runId != run.RunId && runId != run.Best?.RunId)
                    await engine.RemoveVolumeAsync(RunnerNames.Out(runId), CancellationToken.None);
            }
        }
    }

    private bool Detaching => detaching?.Invoke() == true;

    /// <summary>The batch is the benchmark's control arm (ADR 0080).</summary>
    private bool Bare => settings.Request.Driven?.IsBare == true;

    /// <summary>A transition of the task's entry (<see cref="TaskMachine"/>), appended to the batch's task flow; nothing without one.</summary>
    /// <exception cref="TaskEndedException">The journal refused the event because the task has already ended.</exception>
    private async Task RecordAsync(string taskId, TaskEvent e)
    {
        if (tasks is null)
            return;
        try
        {
            await tasks.RecordAsync(taskId, e);
        }
        catch (InvalidOperationException) when (tasks.Ended(taskId) is { } ended)
        {
            throw new TaskEndedException(ended);
        }
    }

    /// <summary>The task ended in the journal before this run's own end: <see cref="Outcome"/> is that end, which the run returns in place of a state machine's refusal.</summary>
    private sealed class TaskEndedException(TaskOutcome outcome) : Exception($"task {outcome.Id} had already ended ({outcome.State.ToString().ToLowerInvariant()}: {outcome.Detail})")
    {
        public TaskOutcome Outcome => outcome;
    }

    private static void DeleteQuietly(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover scratch directory is swept with the worker root; it must not turn a finished task into a failure.
        }
    }
}
