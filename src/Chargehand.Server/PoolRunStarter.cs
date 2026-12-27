using System.Text;
using System.Text.Json;
using Chargehand.Automation;
using Chargehand.Contracts;
using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Intake.Api;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>Starts one pool worker as a driven batch of one task on this server's run service (ADR 0099). The batch is admitted and charged like intake's (<see cref="RunServiceStarter"/>);
/// when it ends, its token use is reported and the worker is released so items enqueued into the scope meanwhile start a successor at the next tick. A batch stopped at the
/// worker's token ceiling hands its items back with a resume card; any other end marks them done (with the status when it did not complete).</summary>
internal sealed class PoolRunStarter(RunService runs, AccountSettings? account, IReadOnlyDictionary<string, AutomationRepository>? repositories, Func<TaskPool> pool,
    TaskPoolSettings settings, Action<string> log, PoolBreakerCheck? breaker = null, IRepositoryHeads? heads = null, ManagedClones? clones = null) : IPoolStarter
{
    /// <summary>The longest one-line title a pool batch gets; pull request titles are cut shorter anyway.</summary>
    public const int MaxTitle = 72;

    /// <summary>The longest run summary a resume card carries.</summary>
    public const int MaxCardDone = 2000;

    /// <summary>Successive workers of one area that may stop at the ceiling before its items end as failed instead of passing on again (a starting value):
    /// an item that outgrows every context would otherwise cost a ceiling per round forever.</summary>
    public static int MaxHandOffsFor(string? size) => size switch { "S" => 3, "L" => 12, _ => 6 };

    /// <summary>The biggest size among a worker's items (one worker carries every item of its scope); null when none sets a size. An unset size counts as M.</summary>
    internal static string? LargestSize(IEnumerable<PoolItem> items)
    {
        var rank = 0;
        string? largest = null;
        foreach (var item in items)
        {
            var r = item.Size switch { "S" => 1, "L" => 3, _ => 2 };
            if (r > rank)
            {
                rank = r;
                largest = item.Size;
            }
        }
        return largest;
    }

    /// <summary>Whether a worker can start on the repository: <c>enqueue</c> refuses the rest, so a queued item never names a scope the starter always refuses.</summary>
    public bool Knows(string repository) => repositories?.ContainsKey(repository) == true;

    public async Task<string?> StartAsync(PoolStartRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (repositories?.GetValueOrDefault(request.Scope.Repository) is not { } repository)
            return $"repository '{request.Scope.Repository}' is not in automation.github.repositories";
        RepositoryRef checkout;
        try
        {
            checkout = await CheckoutAsync(request.Scope.Repository, repository, ct).ConfigureAwait(false);
        }
        catch (IntakeException e)
        {
            await NoteRefusalAsync(request.Scope.Repository, e.Message).ConfigureAwait(false);
            return e.Message;
        }
        var run = new RunRequest("request/v1", $"Pool: {request.Scope.Repository} {request.Scope.Area}.",
            new RequestContext(false, Scheduler.DrivenPreset, Repository: checkout),
            Driven: new RequestDriven([new DrivenTask(request.Worker, Goal: Goal(request), Size: LargestSize(request.Items), Title: Title(request))], MaxParallel: 1, MaxTokensTotal: settings.WorkerTokens));
        var started = await new RunServiceStarter(runs, account).StartAsync(run, false, ct).ConfigureAwait(false);
        if (started.RunId is not { } id)
        {
            var refusal = started.Refusal ?? "the run did not start";
            await NoteRefusalAsync(request.Scope.Repository, refusal).ConfigureAwait(false);
            return refusal;
        }
        _ = Task.Run(() => FinishAsync(id, request.Worker, request.Items), CancellationToken.None);
        return null;
    }

    /// <summary>The checkout and commit a worker starts from. A mount git cannot write (the server's checkouts are read-only) is not fetched into: the repository's managed clone is, as for intake;
    /// without clones the mount's own commit is used and the log says so.</summary>
    internal Task<RepositoryRef> CheckoutAsync(string name, AutomationRepository repository, CancellationToken ct) =>
        new CheckoutSources(heads ?? new GitRepositoryHeads(log, clones), clones, "pool", log, log).CurrentAsync(name, repository.Path, ct);

    /// <summary>After a restart: each live worker whose batch the run service took up again stays live, and its end is watched as if this process had started it.
    /// Returns those workers; the caller releases the rest as lost.</summary>
    public async Task<IReadOnlySet<string>> AdoptAsync(CancellationToken ct)
    {
        var target = pool();
        var live = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (runId, worker) in Resumed(runs.Held, await target.WorkersAsync(ct).ConfigureAwait(false)))
        {
            live.Add(worker.Id);
            var items = await HeldAsync(target, worker, ct).ConfigureAwait(false);
            _ = Task.Run(() => FinishAsync(runId, worker.Id, items), CancellationToken.None);
        }
        return live;
    }

    /// <summary>The items the worker holds, in every area: a worker claims its whole repository, not only the area it started for.</summary>
    internal static async Task<IReadOnlyList<PoolItem>> HeldAsync(TaskPool target, PoolWorker worker, CancellationToken ct) =>
        [.. (await target.ItemsAsync(null, ct).ConfigureAwait(false)).Where(i => i.Worker == worker.Id && i.Status == PoolStatus.Claimed)];

    /// <summary>Each unreleased worker that a resumed batch carries as a task, with that batch's run id; a worker counts once.</summary>
    internal static IReadOnlyList<(string RunId, PoolWorker Worker)> Resumed(IEnumerable<RunHandle> held, IEnumerable<PoolWorker> workers)
    {
        var open = workers.Where(w => w.ReleasedAt is null || w.Reason == SqlitePoolStore.VerifyingReason).ToDictionary(w => w.Id, StringComparer.Ordinal);
        var found = new List<(string, PoolWorker)>();
        foreach (var run in held)
        {
            foreach (var task in run.ResumedTasks)
            {
                if (open.Remove(task, out var worker))
                    found.Add((run.Id, worker));
            }
        }
        return found;
    }

    private async Task NoteRefusalAsync(string repository, string refusal)
    {
        if (breaker is not null)
            await breaker.RefusedAsync(repository, refusal).ConfigureAwait(false);
    }

    private async Task FinishAsync(string runId, string worker, IReadOnlyList<PoolItem> items)
    {
        var ct = CancellationToken.None;
        var target = pool();
        try
        {
            var handle = runs.Find(runId);
            if (handle is not null)
                _ = FreeOnVerifyAsync(handle, target, worker, log);
            await PoolJobLinks.RunAsync(target, items, runId, log).ConfigureAwait(false);
            var result = handle is not null ? await handle.Done.ConfigureAwait(false) : null;
            if (handle is not null)
                await PoolJobLinks.OutcomeAsync(target, items, handle.Seen(), log).ConfigureAwait(false);
            if (result is not null)
                await target.ReportAsync(worker, result.Usage.Input + result.Usage.Output, ct).ConfigureAwait(false);
            await RecordAsync(target, worker, items, result).ConfigureAwait(false);
            if (Card(result, worker, settings.WorkerTokens) is { } card)
            {
                var maxHandOffs = MaxHandOffsFor(LargestSize(items));
                if (await HandOffsAsync(target, worker, ct).ConfigureAwait(false) < maxHandOffs - 1)
                {
                    // The items are still claimed: the release puts them back in the queue and the card goes to the successor.
                    await target.ReleaseAsync(worker, card, ct).ConfigureAwait(false);
                    return;
                }
                await target.EndAsync(worker, [.. items.Select(i => i.Key)], $"failed: {maxHandOffs} workers in a row stopped at the token ceiling", ct).ConfigureAwait(false);
                return;
            }
            if (result?.Error?.Code == ErrorCode.CheckoutHasSecrets && breaker is not null)
            {
                // The repository's own configuration, not a failure of the work.
                await breaker.RefusedAsync(items[0].Repository, result.Error.Message).ConfigureAwait(false);
                await target.EndAsync(worker, [.. items.Select(i => i.Key)], "failed: " + result.Error.Message, ct).ConfigureAwait(false);
                return;
            }
            await target.EndAsync(worker, [.. items.Select(i => i.Key)], DoneReason(result), ct).ConfigureAwait(false);
            breaker?.Finished(items[0].Repository, CountsAsFailure(result));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log($"pool: worker {worker} did not finish cleanly: {e.GetType().Name}");
        }
        finally
        {
            await ReleaseQuietlyAsync(target, worker).ConfigureAwait(false);
        }
    }

    /// <summary>The short result and tokens the answers of these items carry (ADR 0114). One that cannot be written is logged and never stops the run's end.</summary>
    private async Task RecordAsync(TaskPool target, string worker, IReadOnlyList<PoolItem> items, ResultContract? result)
    {
        try
        {
            await target.RecordResultAsync([.. items.Select(i => i.Key)], ShortResult(result, worker), result is null ? null : result.Usage.Input + result.Usage.Output, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log($"pool: worker {worker} result not recorded: {e.GetType().Name}");
        }
    }

    /// <summary>The worker's own row of the batch says what it did; a run without one has only its summary.</summary>
    internal static string? ShortResult(ResultContract? result, string worker) =>
        result is null ? null : Row(result, worker) is { } row && Field(row, "detail") is { Length: > 0 } detail ? detail : result.Summary;

    /// <summary>The worker's model work ends where chargehand's own verification of its branch begins (<c>verify_started</c>): the slot is freed then, so the scope and the window count one live
    /// worker fewer while tests, which need CPU room and no model, run. The items stay claimed until the run ends. Stops when the run does.</summary>
    internal static async Task FreeOnVerifyAsync(RunHandle handle, TaskPool target, string worker, Action<string> log)
    {
        using var over = new CancellationTokenSource();
        _ = handle.Done.ContinueWith(_ => over.Cancel(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try
        {
            await foreach (var e in handle.Events(over.Token).ConfigureAwait(false))
            {
                if (e.Event != RunEventKind.VerifyStarted)
                    continue;
                await target.FreeSlotAsync(worker, CancellationToken.None).ConfigureAwait(false);
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // The run ended without verifying.
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log($"pool: worker {worker} slot was not freed for its verification: {e.GetType().Name}");
        }
    }

    /// <summary>The reason a worker's items are marked done: null when it completed, the error's text when it failed, or the status when the error has no message.</summary>
    internal static string? DoneReason(ResultContract? result) =>
        result is null ? "failed: lost"
        : result.Status == ResultStatus.Completed ? null
        : "failed: " + (result.Error?.Message is { Length: > 0 } message ? message : result.Status.ToString().ToLowerInvariant());

    /// <summary>Whether a run's end counts toward the breaker: a lost run (no result) failed, a cancelled one did not.</summary>
    internal static bool CountsAsFailure(ResultContract? result) =>
        result is null || result is { Status: ResultStatus.Failed } && result.Error?.Code != ErrorCode.Cancelled;

    private async Task ReleaseQuietlyAsync(TaskPool target, string worker)
    {
        try
        {
            await target.ReleaseAsync(worker, null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log($"pool: worker {worker} could not be released: {e.GetType().Name}");
        }
    }

    /// <summary>How many workers of this worker's area, released just before it, stopped at the ceiling in a row. A worker the starter refused or a restart
    /// lost did no work, so it neither counts nor breaks the row.</summary>
    private static async Task<int> HandOffsAsync(TaskPool target, string worker, CancellationToken ct)
    {
        if (await target.WorkerAsync(worker, ct).ConfigureAwait(false) is not { } self)
            return 0;
        return HandOffs(await target.WorkersAsync(ct).ConfigureAwait(false), self);
    }

    internal static int HandOffs(IEnumerable<PoolWorker> workers, PoolWorker self) =>
        workers.Where(w => w.Scope == self.Scope && w.Id != self.Id && w.ReleasedAt is not null && w.StartedAt < self.StartedAt)
            .Where(w => w.Reason is not ("starter" or "lost")).OrderByDescending(w => w.StartedAt).TakeWhile(w => w.Reason == "ceiling").Count();

    /// <summary>The card a batch stopped at its token ceiling leaves; null for any other end. The batch's own error says only that a task did not finish; the
    /// ceiling is on the worker's row of the <c>driven-batch</c> artifact. A worker that used no tokens made no progress, so handing its items back would only
    /// start the same stop again: those items end as failed instead.</summary>
    internal static ResumeCard? Card(ResultContract? result, string worker, long ceiling)
    {
        if (result is not { Status: ResultStatus.Failed } || result.Error?.Code == ErrorCode.Cancelled || Row(result, worker) is not { } row)
            return null;
        if (!row.TryGetProperty("error_code", out var code) || code.ValueKind != JsonValueKind.String || code.GetString() != "cost_cap_reached"
            || !row.TryGetProperty("tokens", out var tokens) || tokens.ValueKind != JsonValueKind.Number || !tokens.TryGetInt64(out var used) || used <= 0)
            return null;
        var done = string.Join(" ", new[] { Field(row, "branch") is { } branch ? $"Branch {branch}." : null, Field(row, "detail") }.OfType<string>());
        done = string.IsNullOrWhiteSpace(done) ? "(the run left no summary)" : done.Trim();
        if (done.Length > MaxCardDone)
            done = done[..(MaxCardDone - 1)] + "…";
        return new ResumeCard(done, "Every item below; check each against the repository before redoing it.", $"The worker's token ceiling of {ceiling} tokens.");
    }

    private static JsonElement? Row(ResultContract result, string worker)
    {
        if (ResultArtifacts.Content(result, "driven-batch") is not { ValueKind: JsonValueKind.Object } artifact || !artifact.TryGetProperty("tasks", out var rows)
            || rows.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind == JsonValueKind.Object && Field(row, "id") == worker)
                return row;
        }
        return null;
    }

    private static string? Field(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;

    internal static string Title(PoolStartRequest request)
    {
        var first = request.Items.Count > 0 ? request.Items[0].Title : request.Scope.Area;
        var title = request.Items.Count > 1 ? $"{request.Scope.Area}: {first} (+{request.Items.Count - 1})" : first;
        title = title.ReplaceLineEndings(" ");
        return title.Length <= MaxTitle ? title : title[..(MaxTitle - 1)] + "…";
    }

    internal static string Goal(PoolStartRequest request)
    {
        var goal = new StringBuilder();
        goal.Append("Work through these items of the area '").Append(request.Scope.Area).Append("' in order, in one branch. Each item is a task from the owner's queue.\n");
        goal.Append("Worker id: ").Append(request.Worker).Append(". To wait on a condition instead of keeping the session open, call the wait tool with this worker id and the item key.\n");
        if (request.Card is { } card)
        {
            goal.Append("\nAn earlier worker on this area stopped at its token ceiling. Its card:\n");
            goal.Append("- Done: ").Append(card.Done).Append('\n');
            goal.Append("- Left: ").Append(card.Left).Append('\n');
            goal.Append("- Stopped: ").Append(card.Stopped).Append('\n');
        }
        for (var i = 0; i < request.Items.Count; i++)
        {
            var item = request.Items[i];
            goal.Append("\n## ").Append(i + 1).Append(". ").Append(item.Title).Append('\n');
            goal.Append("Item key: ").Append(item.Key).Append('\n');
            if (item.PullRequest is { } pr)
                goal.Append("Pull request #").Append(pr).Append('\n');
            goal.Append(item.Body).Append('\n');
        }
        foreach (var issue in request.Items.Select(i => i.Issue).OfType<int>().Distinct())
            goal.Append("\nFixes #").Append(issue).Append(".\n");
        return goal.ToString();
    }
}
