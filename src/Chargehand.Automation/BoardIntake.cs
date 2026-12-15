using System.Globalization;
using Chargehand.Config;
using Chargehand.Contracts;
using Chargehand.Driven;
using Chargehand.Kernel;
using Chargehand.Modules.Intake.Api;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Automation;

/// <summary>Starts driven batches from the work board (ADR 0102), the sibling of <see cref="PlaneIntake"/>. Each poll reads the items in <c>planned</c> and <c>inbox</c> that carry at least one check and
/// name a repository under an allowed root. At most one new item is taken per poll, and only while the load, the running count and the hourly brake allow it: the item is claimed (the board's lock: it
/// becomes this key's and <c>active</c>), then a batch of one task starts with the item's checks as its acceptance. When the batch ends the item gets a post with the pull request (or why there is none)
/// and, on a finished pull request, moves to <c>review</c>. A failed or lost batch leaves the item <c>active</c> with the reason posted, because the intake key can move an item to review only. A claimed
/// item whose batch did not start is started again at the next poll. What it acted on is saved in <see cref="BoardState"/> before the post about it.</summary>
public sealed class BoardIntake(AutomationBoard settings, IBoardHost host, IRunLog log, IRepositoryHeads heads, BoardState state, Func<double?>? load = null, TimeProvider? clock = null,
    Action<string>? warn = null, ManagedClones? clones = null, Func<string, bool>? exists = null)
{
    private const int MaxDetail = 600;

    private readonly TimeProvider _time = clock ?? TimeProvider.System;
    private readonly Action<string> _warn = warn ?? Warned;
    private readonly Func<double?> _load = load ?? LoadPerCpu;
    private readonly CheckoutSources _checkouts = new(heads, clones, "board intake", warn ?? Warned, warn ?? Warned);

    private readonly Func<string, bool> _exists = exists ?? Directory.Exists;

    private static string[] TriggerStates => ["planned", "inbox"];

    private static void Warned(string message) => Console.Error.WriteLine($"chargehand: {message}");

    /// <summary>The busy share of the CPU, from the one reader every load gate uses (<see cref="ProcCpuProbe"/>: measured busy cores, the load average until a window exists); null where the host
    /// does not say. Unknown is not idle: it used to read as 0, so a host with no <c>/proc/loadavg</c> admitted every item whatever its load.</summary>
    public static double? LoadPerCpu() =>
        ProcCpuProbe.Shared.ReadAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult() is { Capacity: > 0 } reading ? reading.Used / reading.Capacity : null;

    /// <summary>Polls until <paramref name="ct"/> ends. A failed poll is reported and tried again at the next one.</summary>
    public async Task RunAsync(IBatchStarter starter, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await PollAsync(starter, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _warn($"board intake: poll failed: {e.Message}");
            }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(settings.PollSeconds), _time, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One pass: report the batches that ended, start the claimed items still waiting for their batch, then take at most one new item.</summary>
    public async Task PollAsync(IBatchStarter starter, CancellationToken ct)
    {
        await ReportEndedAsync(ct);
        foreach (var task in state.Tasks.Where(t => t.Phase == BoardPhase.Running && t.BatchRunId is null).ToList())
            await ResumeAsync(task, starter, ct);
        if (Held() is { } why)
        {
            _warn($"board intake: not taking an item: {why}");
            return;
        }
        var candidates = new List<BoardItem>();
        foreach (var column in TriggerStates)
            candidates.AddRange(await host.ListAsync(column, ct));
        foreach (var item in candidates.Where(i => i.Work is not null && i.Checks.Count > 0).OrderBy(i => i.UpdatedAt))
        {
            var key = KeyOf(item);
            if (state.Handled.Contains(key) || state.Tasks.Any(t => t.Item == item.Id && t.Phase == BoardPhase.Running))
                continue;
            if (Repository(item) is not { } repository)
            {
                SkipOnce(key, $"{item.Id}: no repository under {string.Join(", ", settings.AllowedRoots)} in its paths");
                continue;
            }
            if (await TakeAsync(key, item, repository, starter, ct))
                return;
        }
    }

    private static string KeyOf(BoardItem item) => $"{item.Id}@{item.UpdatedAt.ToString(CultureInfo.InvariantCulture)}";

    private string? Held()
    {
        var now = _time.GetUtcNow();
        if (state.Tasks.Count(t => t.Phase == BoardPhase.Running) >= settings.MaxConcurrent)
            return $"{settings.MaxConcurrent.ToString(CultureInfo.InvariantCulture)} board batches are running";
        if (state.Starts.Count(s => s > now - TimeSpan.FromHours(1)) >= settings.MaxStartsPerHour)
            return $"{settings.MaxStartsPerHour.ToString(CultureInfo.InvariantCulture)} board batches started in the last hour";
        if (settings.MaxLoadPerCpu <= 0)
            return null;
        if (_load() is not { } current)
            return "the load of this host cannot be read";
        return current > settings.MaxLoadPerCpu ? $"load is {current.ToString("0.00", CultureInfo.InvariantCulture)} per CPU, above {settings.MaxLoadPerCpu.ToString("0.00", CultureInfo.InvariantCulture)}" : null;
    }

    private void SkipOnce(string key, string message)
    {
        if (state.Skipped.Add(key))
        {
            _warn($"board intake: {message}");
            state.Save(_time.GetUtcNow());
        }
    }

    /// <summary>The checkout of the first path <c>&lt;root&gt;/&lt;repo&gt;/...</c> whose root is allowed and whose checkout exists: the profile's <c>repositories</c> entry for the repo, else
    /// <c>&lt;workspace_root&gt;/&lt;root&gt;/&lt;repo&gt;</c>, else <c>&lt;workspace_root&gt;/&lt;repo&gt;</c>.</summary>
    private string? Repository(BoardItem item)
    {
        if (settings.WorkspaceRoot is not { } root)
            return null;
        foreach (var path in item.Paths)
        {
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !settings.AllowedRoots.Contains(parts[0], StringComparer.Ordinal) || parts[1] is "." or ".." || parts[1].Contains('*', StringComparison.Ordinal))
                continue;
            var candidates = new List<string>();
            if (settings.Repositories is { } map && map.TryGetValue(parts[1], out var mapped))
                candidates.Add(mapped);
            candidates.Add(Path.Combine(root, parts[0], parts[1]));
            candidates.Add(Path.Combine(root, parts[1]));
            if (candidates.FirstOrDefault(_exists) is { } found)
                return found;
        }
        return null;
    }

    private async Task<bool> TakeAsync(string key, BoardItem item, string repository, IBatchStarter starter, CancellationToken ct)
    {
        try
        {
            await host.ClaimAsync(item.Id, ct);
        }
        catch (IntakeException e)
        {
            // 409: another owner or an overlapping lane; later polls see the item again.
            _warn($"board intake: {item.Id}: not claimed: {e.Message}");
            return false;
        }
        var task = new BoardTask(item.Id, item.Title, null, BoardGoal.TaskId(item.Id), repository, null);
        state.Handled.Add(key);
        state.Tasks.Add(task);
        state.Save(_time.GetUtcNow());
        await TryAsync(item.Id, "the post", () => host.PostAsync(item.Id, "chargehand claimed this item and is starting a batch on it.", ct));
        await ResumeAsync(task, starter, ct, key, item);
        return true;
    }

    private async Task ResumeAsync(BoardTask task, IBatchStarter starter, CancellationToken ct, string? key = null, BoardItem? known = null)
    {
        try
        {
            var item = known ?? await host.ShowAsync(task.Item, ct);
            key ??= KeyOf(item);
            RepositoryRef source;
            try
            {
                source = await _checkouts.CurrentAsync(null, task.Repository, ct);
            }
            catch (IntakeException e)
            {
                _warn($"board intake: {task.Item}: {e.Message}");
                return;
            }
            var goal = new DrivenTask(task.TaskId, Goal: BoardGoal.Build(item), Size: settings.BudgetClass, Acceptance: BoardGoal.Acceptance(item));
            var request = new RunRequest("request/v1", $"Triggered from the board: {task.Item}.", new RequestContext(false, GitHubIntake.Preset, Repository: source),
                Driven: new RequestDriven([goal], MaxParallel: 1, MaxTokensTotal: settings.MaxTokensTotal, MaxUsdTotal: settings.MaxUsdTotal));
            var started = await TriggeredStart.StartAsync(starter, log, state.Starting, state.Save, key, request, _time.GetUtcNow(), ct);
            if (started.RunId is not { } run)
            {
                _warn($"board intake: {task.Item}: the server did not start the batch: {started.Refusal}");
                return;
            }
            var now = _time.GetUtcNow();
            state.Starting.Remove(key);
            state.Replace(task, task with { BatchRunId = run, Started = now });
            state.Starts.Add(now);
            state.Save(now);
            await TryAsync(task.Item, "the post", () => host.PostAsync(task.Item, $"chargehand started run {run} (task {task.TaskId}). The pull request link comes here.", ct));
        }
        catch (IntakeException e)
        {
            _warn($"board intake: {task.Item}: {e.Message}");
        }
    }

    private async Task ReportEndedAsync(CancellationToken ct)
    {
        foreach (var task in state.Tasks.Where(t => t.Phase == BoardPhase.Running && t.BatchRunId is not null).ToList())
        {
            try
            {
                var entry = await log.ReadAsync(task.BatchRunId!, ct);
                if (entry.Run is { } run)
                    await FinishAsync(task, run.Result, ct);
                else if (_time.GetUtcNow() - task.Started > GitHubIntake.LostAfter && (entry.Start is null || !entry.Start.OwnerAlive()))
                    await FinishAsync(task, null, ct);
            }
            catch (IntakeException e)
            {
                _warn($"board intake: {task.Item}: {e.Message}");
            }
        }
    }

    private async Task FinishAsync(BoardTask task, ResultContract? result, CancellationToken ct)
    {
        var row = result is null ? null : BoardOutcome.Of(result, task.TaskId);
        var finished = row is { Status: "completed" };
        var text = Describe(task, result, row);
        state.Replace(task, task with { Phase = BoardPhase.Done });
        state.Save(_time.GetUtcNow());
        try
        {
            await host.PostAsync(task.Item, text, ct);
        }
        catch (IntakeException e) when (e.Status is 404 or 410)
        {
            return;
        }
        if (finished)
            await TryAsync(task.Item, "the move to review", () => host.ReviewAsync(task.Item, ct));
    }

    private static string Describe(BoardTask task, ResultContract? result, BoardOutcome? row)
    {
        if (result is null)
            return $"chargehand lost run {task.BatchRunId}: the server that ran it stopped and did not take it up again. The item stays active.";
        if (row is null)
            return $"chargehand's run {task.BatchRunId} ended without starting the task: {BoardGoal.Cut(result.Error?.Message ?? result.Summary, MaxDetail)}";
        if (row.Status == "completed")
            return $"chargehand finished run {task.BatchRunId}: draft pull request {row.PrUrl}";
        return $"chargehand's run {task.BatchRunId} ended without a finished pull request ({row.Status.Replace('_', ' ')}): {BoardGoal.Cut(row.Detail ?? "no detail", MaxDetail)}"
            + (row.PrUrl is null ? "" : $"\n\nWhat was done so far: {row.PrUrl}");
    }

    private async Task TryAsync(string item, string what, Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (IntakeException e)
        {
            _warn($"board intake: {item}: {what} was not made: {e.Message}");
        }
    }
}
