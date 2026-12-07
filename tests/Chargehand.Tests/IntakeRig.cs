using Chargehand.Automation;
using Chargehand.Config;
using Chargehand.Contracts;
using Chargehand.Driven;
using Chargehand.Modules.Batches.Api;
using Chargehand.Modules.Handover.Api;
using Chargehand.Modules.Intake.Api;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Modules.Tasks.Api;

namespace Chargehand.Tests;

/// <summary>A GitHub that holds issues, label events and comments in memory. Comments intake posts come back from <see cref="CommentsSinceAsync"/> as the App's own, as GitHub would list them.</summary>
internal sealed class FakeGitHub : IIntakeHost
{
    private long _next = 1000;
    private readonly HashSet<int> _pullQueued = [];

    public List<IntakeIssue> Issues { get; } = [];

    public Dictionary<int, LabelEvent> LabelEvents { get; } = [];

    public List<IntakeComment> Comments { get; } = [];

    public List<(int Issue, string Body)> Posted { get; } = [];

    public int EventReads { get; private set; }

    public bool CommentsFail { get; set; }

    public string? FailFor { get; set; }

    /// <summary>How many of the next reads time out the way an <see cref="HttpClient"/> does: a cancellation the caller did not ask for.</summary>
    public int TimeOuts { get; set; }

    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    private void Check(string repository)
    {
        if (TimeOuts > 0 && TimeOuts-- > 0)
            throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing.", new TimeoutException());
        if (repository == FailFor)
            throw new IntakeException("GitHub answered 500 to the request", 500);
    }

    public Task<IReadOnlyList<IntakeIssue>> LabeledAsync(string repository, string label, CancellationToken ct)
    {
        Check(repository);
        return Task.FromResult<IReadOnlyList<IntakeIssue>>([.. Issues.Where(i => i.Labels.Contains(label, StringComparer.OrdinalIgnoreCase))]);
    }

    public Task<LabelEvent?> LastLabelEventAsync(string repository, int number, string label, CancellationToken ct)
    {
        EventReads++;
        return Task.FromResult(LabelEvents.GetValueOrDefault(number));
    }

    public Task<IntakeIssue> GetAsync(string repository, int number, CancellationToken ct) => Task.FromResult(Issues.Single(i => i.Number == number));

    public Task<IReadOnlyList<IntakeComment>> CommentsSinceAsync(string repository, DateTimeOffset since, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<IntakeComment>>([.. Comments.Where(c => c.UpdatedAt >= since)]);

    /// <summary>The open issues <see cref="OpenIssuesAsync"/> returns; separate from <see cref="Issues"/>, which holds the labelled ones.</summary>
    public List<IntakeIssue> OpenIssues { get; } = [];

    public Dictionary<int, IssueState> IssueStates { get; } = [];

    /// <summary>Per-repository open issues; a repository listed here does not read <see cref="OpenIssues"/>.</summary>
    public Dictionary<string, List<IntakeIssue>> OpenIssuesByRepo { get; } = [];

    /// <summary>Per-repository issue states; read before <see cref="IssueStates"/>.</summary>
    public Dictionary<(string Repository, int Number), IssueState> RepoIssueStates { get; } = [];

    /// <summary>Every comment posted, with its repository.</summary>
    public List<(string Repository, int Number, string Body)> RepoComments { get; } = [];

    /// <summary>Repositories whose open-issue, state, label, issue-create and body-edit calls throw an <see cref="IntakeException"/>.</summary>
    public HashSet<string> SweepFailFor { get; } = [];

    /// <summary>Issues whose label write throws; every other call works.</summary>
    public HashSet<(string Repository, int Number)> SetLabelsFailFor { get; } = [];

    public List<(string Repository, SweepLabel Label)> SyncedLabels { get; } = [];

    public Dictionary<string, LabelSync> SyncResults { get; } = [];

    public List<(string Repository, int Number, string Label)> LabelAdds { get; } = [];

    public List<(string Repository, int Number, string Label)> LabelRemoves { get; } = [];

    public List<(string Repository, string Title, string Body, int Number)> CreatedIssues { get; } = [];

    public List<(string Repository, int Number, string Body)> EditedBodies { get; } = [];

    private void SweepCheck(string repository)
    {
        if (SweepFailFor.Contains(repository))
            throw new IntakeException("GitHub answered 500 to the request", 500);
    }

    public Task<IReadOnlyList<IntakeIssue>> OpenIssuesAsync(string repository, CancellationToken ct)
    {
        SweepCheck(repository);
        return Task.FromResult<IReadOnlyList<IntakeIssue>>([.. (OpenIssuesByRepo.TryGetValue(repository, out var own) ? own : OpenIssues).Where(i => !i.IsPullRequest)]);
    }

    public Task<IssueState?> IssueStateAsync(string repository, int number, CancellationToken ct)
    {
        SweepCheck(repository);
        if (RepoIssueStates.TryGetValue((repository, number), out var own))
            return Task.FromResult<IssueState?>(own);
        return Task.FromResult(IssueStates.TryGetValue(number, out var state) ? state : (IssueState?)null);
    }

    public Task<LabelSync> SyncLabelAsync(string repository, SweepLabel label, CancellationToken ct)
    {
        SweepCheck(repository);
        SyncedLabels.Add((repository, label));
        return Task.FromResult(SyncResults.GetValueOrDefault(label.Name, LabelSync.Unchanged));
    }

    public Task SetLabelsAsync(string repository, int number, IReadOnlyList<string> add, IReadOnlyList<string> remove, CancellationToken ct)
    {
        SweepCheck(repository);
        if (SetLabelsFailFor.Contains((repository, number)))
            throw new IntakeException("GitHub answered 500 to the label write", 500);
        LabelAdds.AddRange(add.Select(l => (repository, number, l)));
        LabelRemoves.AddRange(remove.Select(l => (repository, number, l)));
        return Task.CompletedTask;
    }

    /// <summary>The create that fails with a 500 when this many issues exist already; null: none fails.</summary>
    public int? CreateFailsAfter { get; set; }

    public Task<int> CreateIssueAsync(string repository, string title, string body, CancellationToken ct)
    {
        SweepCheck(repository);
        if (CreatedIssues.Count == CreateFailsAfter)
            throw new IntakeException("GitHub answered 500 to the create", 500);
        var number = 5000 + CreatedIssues.Count;
        CreatedIssues.Add((repository, title, body, number));
        return Task.FromResult(number);
    }

    public Task EditBodyAsync(string repository, int number, string body, CancellationToken ct)
    {
        SweepCheck(repository);
        EditedBodies.Add((repository, number, body));
        return Task.CompletedTask;
    }

    public Dictionary<int, IntakePull> Pulls { get; } = [];

    public List<ReviewComment> ReviewComments { get; } = [];

    public int PullReads { get; private set; }

    /// <summary>A pull request GitHub answers 500 for once the first reads (the queueing) are done.</summary>
    public int? PullFails { get; set; }

    public Task<IntakePull> GetPullAsync(string repository, int number, CancellationToken ct)
    {
        PullReads++;
        if (PullFails == number && PullReads > 1 && _pullQueued.Contains(number))
            throw new IntakeException("GitHub answered 500 to the pull request", 500);
        _pullQueued.Add(number);
        return Task.FromResult(Pulls.TryGetValue(number, out var pull) ? pull : throw new IntakeException("GitHub answered 404 to the pull request", 404));
    }

    public Task<IReadOnlyList<ReviewComment>> ReviewCommentsSinceAsync(string repository, DateTimeOffset since, CancellationToken ct)
    {
        Check(repository);
        return Task.FromResult<IReadOnlyList<ReviewComment>>([.. ReviewComments.Where(c => c.UpdatedAt >= since)]);
    }

    public Task<IReadOnlyList<string>> CommentBodiesByAsync(string repository, int number, string login, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>([.. Comments.Where(c => c.IssueNumber == number && string.Equals(c.Author, login, StringComparison.OrdinalIgnoreCase)).OrderBy(c => c.Id).Select(c => c.Body)]);

    public Task<IReadOnlyList<string>> CommentBodiesAsync(string repository, int number, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>([.. Comments.Where(c => c.IssueNumber == number).OrderBy(c => c.Id).Select(c => c.Body)]);

    public bool CommentsReadFailFor { get; set; }

    public Task<IReadOnlyList<IntakeComment>> CommentsAsync(string repository, int number, CancellationToken ct) =>
        CommentsReadFailFor ? throw new IntakeException("GitHub answered 500 to the conversation", 500) : Task.FromResult<IReadOnlyList<IntakeComment>>([.. Comments.Where(c => c.IssueNumber == number).OrderBy(c => c.Id)]);

    public long AddReview(int pull, string author, string body, string path, int? line, bool reply, DateTimeOffset at)
    {
        var id = _next++;
        ReviewComments.Add(new ReviewComment(id, pull, author, body, path, line, reply, at));
        return id;
    }

    public List<ReviewablePull> OpenPulls { get; } = [];

    public Dictionary<int, string> Diffs { get; } = [];

    public int? DiffFailsWith { get; set; }

    public Task<IReadOnlyList<ReviewablePull>> OpenPullsAsync(string repository, CancellationToken ct) => Task.FromResult<IReadOnlyList<ReviewablePull>>([.. OpenPulls]);

    /// <summary>The logins that reviewed a pull request, by number.</summary>
    public Dictionary<int, List<string>> Reviewers { get; } = [];

    public Task<IReadOnlyList<string>> ReviewersAsync(string repository, int number, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>([.. Reviewers.GetValueOrDefault(number) ?? []]);

    /// <summary>The paths each pull request changes, by number.</summary>
    public Dictionary<int, List<string>> PullFiles { get; } = [];

    public Task<IReadOnlyList<string>> PullFilesAsync(string repository, int number, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>([.. PullFiles.GetValueOrDefault(number) ?? []]);

    public Task<string> PullDiffAsync(string repository, int number, CancellationToken ct) =>
        DiffFailsWith is { } status ? throw new IntakeException($"GitHub answered {status} to the diff", status) : Task.FromResult(Diffs.GetValueOrDefault(number, "diff --git a/x b/x"));

    public Task<long> CommentAsync(string repository, int number, string body, CancellationToken ct)
    {
        if (CommentsFail)
            throw new IntakeException("GitHub answered 500 to the comment", 500);
        var id = _next++;
        Posted.Add((number, body));
        RepoComments.Add((repository, number, body));
        Comments.Add(new IntakeComment(id, number, "chargehand[bot]", body, Now()));
        return Task.FromResult(id);
    }

    public List<InstalledRepository> Installed { get; } = [];

    public bool InstalledFails { get; set; }

    /// <summary>Repositories that have the trigger label; <see cref="EnsureLabelAsync"/> adds to it.</summary>
    public HashSet<string> LabelledRepositories { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> LabelsCreated { get; } = [];

    public Task<IReadOnlyList<InstalledRepository>> InstalledRepositoriesAsync(CancellationToken ct) =>
        InstalledFails ? throw new IntakeException("GitHub answered 500 to the installation's repositories", 500) : Task.FromResult<IReadOnlyList<InstalledRepository>>([.. Installed]);

    public Task<bool> EnsureLabelAsync(string repository, string label, CancellationToken ct)
    {
        Check(repository);
        if (!LabelledRepositories.Add(repository))
            return Task.FromResult(false);
        LabelsCreated.Add($"{repository}:{label}");
        return Task.FromResult(true);
    }

    public long Add(int issue, string author, string body, DateTimeOffset at)
    {
        var id = _next++;
        Comments.Add(new IntakeComment(id, issue, author, body, at));
        return id;
    }
}

internal sealed class FakeStarter(FakeRunLog log) : IBatchStarter
{
    public List<RunRequest> Started { get; } = [];

    /// <summary>The <c>budgetIsCap</c> each start was sent with, in order.</summary>
    public List<bool> BudgetIsCap { get; } = [];

    public string? Refuse { get; set; }

    /// <summary>The code <see cref="Refuse"/> is refused with; null (the default) for a refusal with no code, as most of them have.</summary>
    public string? RefuseCode { get; set; }

    /// <summary>How many starts the account admits in all, as a money cap that covers that many; null: no cap.</summary>
    public int? Allowance { get; set; }

    /// <summary>The process dies at the next start: before the batch exists (<c>before</c>) or after it, before the caller learns its id (<c>after</c>).</summary>
    public string? Die { get; set; }

    /// <summary>Every call to <see cref="StartAsync(RunRequest, CancellationToken)"/>, refused or not.</summary>
    public int Attempts { get; private set; }

    public Task<BatchStart> StartAsync(RunRequest request, bool budgetIsCap, CancellationToken ct)
    {
        BudgetIsCap.Add(budgetIsCap);
        return StartAsync(request, ct);
    }

    public Task<BatchStart> StartAsync(RunRequest request, CancellationToken ct)
    {
        Attempts++;
        if (BudgetIsCap.Count < Started.Count + 1)
            BudgetIsCap.Add(false);
        if (Refuse is not null)
            return Task.FromResult(new BatchStart(null, Refuse, RefuseCode));
        if (Started.Count >= Allowance)
            return Task.FromResult(new BatchStart(null, "account 'automation': budget_exceeded: max_usd_per_day"));
        if (Die == "before")
            throw new InvalidOperationException("the process died");
        Started.Add(request);
        var run = $"run-{Started.Count}";
        log.Start(run, request);
        if (Die == "after")
            throw new InvalidOperationException("the process died");
        return Task.FromResult(new BatchStart(run));
    }
}

internal sealed class FakeHeads : IRepositoryHeads
{
    public string Commit { get; set; } = "abc1234def5678abc1234def5678abc1234def56";

    /// <summary>The claims on issues, by issue number.</summary>
    public Dictionary<int, IssueClaim> Claims { get; } = [];

    public Task<IssueClaim?> ClaimAsync(string path, int issue, CancellationToken ct) => Task.FromResult(Claims.GetValueOrDefault(issue));

    /// <summary>The paths asked for a commit, in order.</summary>
    public List<string> Asked { get; } = [];

    /// <summary>Checkouts that cannot be written, and what fetching into them says.</summary>
    public Dictionary<string, ReadOnlyCheckoutException> ReadOnly { get; } = [];

    public Task<string> CurrentCommitAsync(string path, CancellationToken ct)
    {
        Asked.Add(path);
        return ReadOnly.TryGetValue(path, out var e) ? throw e : Task.FromResult(Commit);
    }

    /// <summary>The commit a pull request's head fetches to; unset, the one the listing named.</summary>
    public Dictionary<int, string> PullHeads { get; } = [];

    public List<int> Fetched { get; } = [];

    /// <summary>The checkouts pull request heads were fetched into, in order.</summary>
    public List<string> FetchedInto { get; } = [];

    /// <summary>Pull requests whose head cannot be fetched, as GitHub answers for one that is gone.</summary>
    public HashSet<int> Unfetchable { get; } = [];

    public Func<int, string> Listed { get; set; } = _ => "";

    public Task<string> FetchPullHeadAsync(string path, int number, CancellationToken ct)
    {
        Fetched.Add(number);
        if (Unfetchable.Contains(number))
            throw new IntakeException($"could not fetch the head of pull request {number}: fatal: couldn't find remote ref refs/pull/{number}/head");
        FetchedInto.Add(path);
        return ReadOnly.TryGetValue(path, out var e) ? throw e : Task.FromResult(PullHeads.GetValueOrDefault(number) ?? Listed(number));
    }
}

internal sealed class FakeRunLog : IRunLog
{
    private readonly Dictionary<string, StartRecord> _starts = [];
    private readonly Dictionary<string, RunRecord> _runs = [];

    public void Start(string run, RunRequest request) => _starts[run] = new StartRecord(run, DateTimeOffset.UtcNow, "trace", request, Environment.ProcessId, BootId: ProcessBoot.Id);

    /// <summary>Ends a batch with the outcomes of its tasks, as the driver would write them.</summary>
    public void End(string run, params TaskOutcome[] outcomes) =>
        _runs[run] = new RunRecord(run, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "driven", null, null, DrivenResult.BuildBatch(run, "trace", "", new BatchOutcome(outcomes, null), "environment", false, "1.0"));

    /// <summary>The run record of a task's own session, with the questions it asked.</summary>
    public void Asked(string run, params string[] questions) =>
        _runs[run] = new RunRecord(run, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "driven", null, null,
            DrivenResult.BuildBatch(run, "trace", "", new BatchOutcome([new TaskOutcome("t", TaskState.NeedsInput)], null), "environment", false, "1.0") with { OpenQuestions = questions });

    /// <summary>The own run of a task, as the driver writes it: a child of its batch, with the branch it pushed.</summary>
    public void TaskRun(string run, string batch, string branch, string summary = "Added the retry.")
    {
        _starts[run] = new StartRecord(run, DateTimeOffset.UtcNow, "trace", Runs.DraftRequest(), Environment.ProcessId, batch, ProcessBoot.Id);
        var result = DrivenResult.BuildBatch(run, "trace", "", new BatchOutcome([IntakeRig.Pr()], null), "environment", false, "1.0");
        _runs[run] = new RunRecord(run, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "driven", null, null, result with
        {
            Summary = summary,
            Artifacts = [Inline("branch", new { branch, commit = "def5678", @base = "abc1234def5678abc1234def5678abc1234def56", pushed = true })],
        });
    }

    private static readonly System.Text.Json.JsonSerializerOptions SnakeCase = new() { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower };

    private static Artifact Inline(string kind, object value)
    {
        var content = System.Text.Json.JsonSerializer.Serialize(value, SnakeCase);
        return new Artifact(kind, "application/json", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content))), Content: content);
    }

    /// <summary>Ends a plain (not driven) run with a result, as the run service writes it.</summary>
    public void Finish(string run, ResultStatus status, string summary, IReadOnlyList<Claim>? claims = null, IReadOnlyList<Evidence>? evidence = null, ResultError? error = null) =>
        _runs[run] = new RunRecord(run, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "review", null, null,
            new ResultContract("result/v1", run, "worker", new string('0', 32), new PromptChain([], new AsSent("v", "build", "m", "2026-10-18")), status, summary, claims ?? [], evidence ?? [], [], [], 0.8, new Usage(0, 0, 0, 0, null), error));

    public void Forget(string run) => _starts.Remove(run);

    public Task AppendAsync(StartRecord record, CancellationToken ct) => Task.CompletedTask;

    public Task AppendAsync(CallRecord record, CancellationToken ct) => Task.CompletedTask;

    public Task AppendAsync(RunRecord record, CancellationToken ct) => Task.CompletedTask;

    public Task<RunEntry> ReadAsync(string runId, CancellationToken ct) => Task.FromResult(new RunEntry(_starts.GetValueOrDefault(runId), _runs.GetValueOrDefault(runId), []));

    public Task<IReadOnlyList<RunSummary>> ListAsync(RunListQuery query, CancellationToken ct) => Task.FromResult<IReadOnlyList<RunSummary>>([.. _starts.Values.Select(start =>
    {
        _runs.TryGetValue(start.RunId, out var run);
        return new RunSummary("run-summary/v1", start.RunId, run is null ? RunState.Running : RunStatus.StateOf(run.Result.Status), start.Request.Context.Preset, start.Started, start.ParentRunId,
            Branch: Branch(run?.Result));
    }).OrderByDescending(r => r.StartedAt).Take(query.Limit)]);

    private static string? Branch(ResultContract? result)
    {
        if (result?.Artifacts.FirstOrDefault(a => a.Kind == "branch")?.Content is not { } content)
            return null;
        using var doc = System.Text.Json.JsonDocument.Parse(content);
        return doc.RootElement.GetProperty("branch").GetString();
    }
}

/// <summary>Intake wired to fakes, with its state in a file so a restart can be tried.</summary>
internal sealed class IntakeRig : IDisposable
{
    public const string Repo = "octo/repo";
    public const string Author = "alice";

    private readonly TempDir _dir = new();
    private readonly IntegratorPolicy? _policy;
    private readonly ManagedClones? _clones;
    private readonly Integrator? _approver;

    public IntakeRig(AutomationGitHub? settings = null, IntegratorPolicy? policy = null, ManagedClones? clones = null, Integrator? approver = null)
    {
        _approver = approver;
        _policy = policy;
        _clones = clones;
        Settings = settings ?? new AutomationGitHub(new Dictionary<string, AutomationRepository> { [Repo] = new("/srv/repos/repo") }, [Author]);
        Starter = new FakeStarter(Log);
        GitHub.Now = () => Time.GetUtcNow();
        Intake = Build();
    }

    public AutomationGitHub Settings { get; }

    public FakeGitHub GitHub { get; } = new();

    public FakeRunLog Log { get; } = new();

    public FakeStarter Starter { get; }

    public FakeHeads Heads { get; } = new();

    public ManualTimeProvider Time { get; } = new();

    public List<string> Warnings { get; } = [];

    public List<string> Infos { get; } = [];

    public GitHubIntake Intake { get; private set; }

    public DateTimeOffset Now => Time.GetUtcNow();

    /// <summary>An open pull request GitHub lists, whose head fetches to its listed sha.</summary>
    public ReviewablePull OpenPull(int number, string sha, string author = Author, bool draft = false, string title = "Retry the call", string body = "Gives up less often.", string branch = "")
    {
        var pull = new ReviewablePull(number, title, body, author, sha, draft, branch);
        GitHub.OpenPulls.RemoveAll(p => p.Number == number);
        GitHub.OpenPulls.Add(pull);
        Heads.Listed = n => GitHub.OpenPulls.Single(p => p.Number == n).HeadSha;
        return pull;
    }

    private string StatePath => Path.Combine(_dir.Path, "intake", "github.json");

    /// <summary>The state file itself, for a test that checks what is written to disk.</summary>
    public string StateFile => StatePath;

    public IntakeState State => IntakeState.Load(StatePath);

    private GitHubIntake Build() => new(Settings, GitHub, Log, Heads, IntakeState.Load(StatePath), Time, Warnings.Add, _policy, IntakeSources.Load(SourcesPath), _clones, Infos.Add,
        subscriptionResetsAt: now => RateLimitUntil > now ? RateLimitUntil : null, quotaWindow: now => QuotaWindow?.Invoke(now), pooled: (repository, issue, ct) => Pooled?.Invoke(repository, issue, ct) ?? Task.FromResult(false), approver: _approver,
        subgateHoldUntil: ct => SubgateHold?.Invoke(ct) ?? Task.FromResult<DateTimeOffset?>(null));

    /// <summary>Whether the task pool holds an open item for an issue; null: none does.</summary>
    public Func<string, int, CancellationToken, Task<bool>>? Pooled { get; set; }

    /// <summary>The subscription window the quota harvester reads (issue #792); null: none is known.</summary>
    public Func<DateTimeOffset, QuotaWindow?>? QuotaWindow { get; set; }

    /// <summary>When the rate-limit pause a running task reported ends; null: none.</summary>
    public DateTimeOffset? RateLimitUntil { get; set; }

    public Func<CancellationToken, Task<DateTimeOffset?>>? SubgateHold { get; set; }

    private string SourcesPath => Path.Combine(_dir.Path, "intake", "sources.json");

    /// <summary>The switches as a new process would read them.</summary>
    public IntakeSources Sources => IntakeSources.Load(SourcesPath);

    /// <summary>A new process on the same state file.</summary>
    public void Restart() => Intake = Build();

    public Task Poll() => Intake.PollAsync(Starter, default);

    public static IntakeIssue Issue(int number, string title = "Add a retry", string body = "The client gives up on the first error.", string author = "bob", IEnumerable<string>? labels = null,
        DateTimeOffset? updated = null) => new(number, title, body, author, false, [.. labels ?? []], updated ?? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    /// <summary>An open issue that carries the trigger label, applied by <paramref name="actor"/>.</summary>
    public IntakeIssue Labeled(int number, string actor = Author, long eventId = 1, params string[] more)
    {
        var issue = Issue(number, labels: ["chargehand", .. more], updated: Now);
        GitHub.Issues.RemoveAll(i => i.Number == number);
        GitHub.Issues.Add(issue);
        GitHub.LabelEvents[number] = new LabelEvent(eventId, actor);
        return issue;
    }

    /// <summary>An issue with no label, for a comment to mention the bot on.</summary>
    public IntakeIssue Plain(int number, string title = "Add a retry")
    {
        var issue = Issue(number, title, updated: Now);
        GitHub.Issues.Add(issue);
        return issue;
    }

    /// <summary>A pull request chargehand opened for <paramref name="branch"/> (a task's pull request), open and in the repository itself.</summary>
    public IntakePull Pull(int number, string branch = "chargehand/task-run", bool open = true, string? headRepository = null)
    {
        var pull = new IntakePull(number, branch, headRepository ?? Repo, Repo, open);
        GitHub.Pulls[number] = pull;
        GitHub.Issues.RemoveAll(i => i.Number == number);
        GitHub.Issues.Add(new IntakeIssue(number, "A pull request", "", "chargehand[bot]", true, [], Now));
        return pull;
    }

    public long Review(int pull, string author, string body, string path = "src/Retry.cs", int? line = 12, bool reply = false)
    {
        Time.Advance(TimeSpan.FromSeconds(1));
        return GitHub.AddReview(pull, author, body, path, line, reply, Now);
    }

    public long Comment(int issue, string author, string body)
    {
        Time.Advance(TimeSpan.FromSeconds(1));
        return GitHub.Add(issue, author, body, Now);
    }

    public static TaskOutcome Pr(string task = "issue-7", string url = "https://github.example.test/octo/repo/pull/9", string run = "task-run") =>
        new(task, TaskState.Completed, run, null, null, 0, 100, "chargehand/" + run, url);

    public void Dispose() => _dir.Dispose();
}
