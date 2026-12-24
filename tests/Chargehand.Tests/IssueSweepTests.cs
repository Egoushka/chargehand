using Chargehand.Automation;
using Chargehand.Modules.Events.Api;
using Chargehand.Modules.Intake.Api;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Tests;

public sealed class IssueSweepTests : IDisposable
{
    private const string App = "owner/app";
    private const string Infra = "owner/infra";

    private readonly TempDir _dir = new();
    private readonly FakeGitHub _github = new();
    private readonly FakeSorter _sorter = new();
    private readonly FakeSplitter _splitter = new();
    private readonly FakeEvents _events = new();
    private readonly SqlitePoolStore _store;
    private readonly TaskPool _pool;
    private readonly ManualTimeProvider _time = new();

    public IssueSweepTests()
    {
        _store = SqlitePoolStore.Open(Path.Combine(_dir.Path, "pool.db"));
        _pool = new TaskPool(_store, new TaskPoolSettings(), [], new NoStarter(), _time);
    }

    public void Dispose()
    {
        _store.Dispose();
        _dir.Dispose();
    }

    private IssueSweep Sweep(int max = 200, params string[] repositories) => new(
        new SweepSettings(Enabled: true, MaxSortsPerSweep: max),
        (repositories.Length == 0 ? [App, Infra] : repositories).ToDictionary(r => r, r => new AutomationRepository(Path.Combine(_dir.Path, r.Replace('/', '-')))),
        _github, _sorter, new SweepState(Path.Combine(_dir.Path, "sweep.json")), _pool, _events, new IntakeState(), new FakeHeads(),
        new HashSet<string> { "alice", "chargehand[bot]" }, _splitter, _time);

    private static IntakeIssue Issue(int n, string title = "Plain", string body = "", params string[] labels) =>
        new(n, title, body, "alice", false, labels, DateTimeOffset.UnixEpoch.AddMinutes(n));

    private void Seed()
    {
        _github.OpenIssuesByRepo[App] = [Issue(1, labels: "you"), Issue(2, body: "Blocked by #99"), Issue(3, body: "Blocked by #98"), Issue(4, "Epic"), Issue(5, labels: "agent:skip")];
        _github.OpenIssuesByRepo[Infra] = [Issue(1), Issue(2), Issue(3), Issue(4), Issue(5, labels: "in-progress")];
        _github.RepoIssueStates[(App, 99)] = IssueState.Open;
        _github.RepoIssueStates[(App, 98)] = IssueState.Closed;
        _sorter.Verdicts["Epic"] = SweepVerdict.Epic;
    }

    [Fact]
    public async Task Ten_issues_two_repositories()
    {
        Seed();
        var report = await Sweep().RunAsync("manual", CancellationToken.None);

        Assert.Equal(6, _sorter.Calls);
        Assert.Equal(5, (await _pool.ItemsAsync(null, CancellationToken.None)).Count);
        Assert.Equal(1, _splitter.Calls);
        Assert.Equal(5, report.Repositories.Sum(r => r.Enqueued));
        Assert.Contains((App, 2, SweepLabels.Blocked), _github.LabelAdds);
        Assert.DoesNotContain(_github.LabelAdds, a => a.Repository == App && a.Number == 2 && a.Label.StartsWith("size:", StringComparison.Ordinal));
        Assert.Contains((App, 3, SweepLabels.Ready), _github.LabelAdds);
        Assert.Contains((App, 4, SweepLabels.Epic), _github.LabelAdds);
        Assert.Contains((Infra, 1, "size:M"), _github.LabelAdds);
        Assert.DoesNotContain(_github.LabelAdds, a => a.Repository == App && a.Number is 1 or 5);
        Assert.All(_github.RepoComments, c => Assert.StartsWith("<!-- chargehand-sweep -->", c.Body));
        Assert.Equal(1, _events.Count("chargehand.sweep.started"));
        Assert.Equal(1, _events.Count("chargehand.sweep.finished"));
    }

    private async Task QueueSweepItemsAsync(int from, int count)
    {
        for (var n = from; n < from + count; n++)
            await _pool.EnqueueAsync(new EnqueueRequest(App, $"issue-{n}", $"Queued {n}", "body", Source: "sweep", Issue: n), CancellationToken.None);
    }

    private async Task FinishTwoInTheLastIntervalAsync()
    {
        await QueueSweepItemsAsync(900, 2);
        _time.Advance(TimeSpan.FromHours(8));
        var keys = (await _pool.ItemsAsync(null, CancellationToken.None)).Select(i => i.Key).ToList();
        await _pool.DoneAsync(keys, "merged", CancellationToken.None);
    }

    [Fact]
    public async Task A_pool_that_finishes_two_per_interval_with_ten_queued_gets_no_new_items()
    {
        await FinishTwoInTheLastIntervalAsync();
        await QueueSweepItemsAsync(100, 10);
        _github.OpenIssuesByRepo[App] = [.. Enumerable.Range(100, 10).Select(n => Issue(n)), Issue(1), Issue(2), Issue(3)];

        var report = await Sweep(200, App).RunAsync("schedule", CancellationToken.None);

        Assert.Equal(0, report.Repositories.Sum(r => r.Enqueued));
        Assert.Equal(10, (await _pool.ItemsAsync(null, CancellationToken.None)).Count(i => i.Status == PoolStatus.Queued));
    }

    [Fact]
    public async Task A_pool_that_finishes_two_per_interval_admits_only_what_fits_beside_what_is_queued()
    {
        await FinishTwoInTheLastIntervalAsync();
        await QueueSweepItemsAsync(100, 1);
        _github.OpenIssuesByRepo[App] = [Issue(100), Issue(1), Issue(2), Issue(3)];

        var report = await Sweep(200, App).RunAsync("schedule", CancellationToken.None);

        Assert.Equal(1, report.Repositories.Sum(r => r.Enqueued));
    }

    [Fact]
    public async Task With_no_history_every_open_ready_issue_is_admitted()
    {
        await QueueSweepItemsAsync(100, 10);
        _github.OpenIssuesByRepo[App] = [.. Enumerable.Range(100, 10).Select(n => Issue(n)), Issue(1), Issue(2), Issue(3)];

        var report = await Sweep(200, App).RunAsync("schedule", CancellationToken.None);

        Assert.Equal(3, report.Repositories.Sum(r => r.Enqueued));
    }

    [Fact]
    public async Task Second_sweep_unchanged_makes_no_calls()
    {
        Seed();
        var sweep = Sweep();
        await sweep.RunAsync("manual", CancellationToken.None);
        var calls = _sorter.Calls;
        var comments = _github.RepoComments.Count;

        var second = await sweep.RunAsync("schedule", CancellationToken.None);

        Assert.Equal(calls, _sorter.Calls);
        Assert.Equal(0, second.Repositories.Sum(r => r.Enqueued));
        Assert.Equal(comments, _github.RepoComments.Count);
    }

    [Fact]
    public async Task Every_sweep_syncs_the_labels_of_each_repository()
    {
        Seed();
        await Sweep().RunAsync("manual", CancellationToken.None);

        Assert.Equal(SweepLabels.All.Count, _github.SyncedLabels.Count(s => s.Repository == App));
        Assert.Equal(SweepLabels.All.Count, _github.SyncedLabels.Count(s => s.Repository == Infra));
    }

    [Fact]
    public async Task Unreadable_blocker_does_not_block()
    {
        _github.OpenIssuesByRepo[App] = [Issue(1, "Ask", body: "Depends on #7")];
        _sorter.Verdicts["Ask"] = SweepVerdict.NeedsOwner;

        await Sweep(repositories: App).RunAsync("manual", CancellationToken.None);

        Assert.Equal(1, _sorter.Calls);
        Assert.Contains((App, 1, SweepLabels.NeedsYou), _github.LabelAdds);
        Assert.Contains("owner/app#7", Assert.Single(_github.RepoComments).Body);
    }

    [Fact]
    public async Task A_failing_repository_is_a_problem_and_others_continue()
    {
        Seed();
        _github.SweepFailFor.Add(Infra);

        var report = await Sweep().RunAsync("manual", CancellationToken.None);

        Assert.NotNull(report.Repositories.Single(r => r.Repository == Infra).Problem);
        Assert.Null(report.Repositories.Single(r => r.Repository == App).Problem);
        Assert.DoesNotContain(_github.LabelAdds, a => a.Repository == Infra);
        Assert.DoesNotContain(_github.RepoComments, c => c.Repository == Infra);
        Assert.NotEmpty(_github.LabelAdds);
        Assert.Equal(1, _events.Count("chargehand.sweep.problem"));
    }

    [Fact]
    public async Task At_most_max_sorts_per_sweep_model_calls()
    {
        _github.OpenIssuesByRepo[App] = [.. Enumerable.Range(1, 250).Select(n => Issue(n))];

        await Sweep(repositories: App).RunAsync("manual", CancellationToken.None);

        Assert.Equal(200, _sorter.Calls);
    }

    [Fact]
    public async Task A_changed_verdict_is_commented_once_and_a_split_epic_is_left_alone()
    {
        _github.OpenIssuesByRepo[App] = [Issue(1, "Epic", "Done.\n<!-- chargehand-split -->")];
        _sorter.Verdicts["Epic"] = SweepVerdict.Epic;

        await Sweep(repositories: App).RunAsync("manual", CancellationToken.None);

        Assert.Equal(0, _splitter.Calls);
        Assert.Single(_github.RepoComments);
    }

    [Fact]
    public async Task Priority_labels_set_the_pool_priority()
    {
        _github.OpenIssuesByRepo[App] = [Issue(1, labels: "priority:urgent"), Issue(2, labels: "priority:high"), Issue(3)];

        await Sweep(repositories: App).RunAsync("manual", CancellationToken.None);

        var items = await _pool.ItemsAsync(null, CancellationToken.None);
        Assert.Equal(2, items.Single(i => i.Issue == 1).Priority);
        Assert.Equal(1, items.Single(i => i.Issue == 2).Priority);
        Assert.Equal(0, items.Single(i => i.Issue == 3).Priority);
        Assert.All(items, i => Assert.Equal($"issue-{i.Issue}", i.Area));
    }

    [Fact]
    public async Task First_ready_verdict_posts_no_comment()
    {
        _github.OpenIssuesByRepo[App] = [Issue(1)];

        await Sweep(repositories: App).RunAsync("manual", CancellationToken.None);

        Assert.Empty(_github.RepoComments);
    }

    [Fact]
    public async Task First_needs_owner_verdict_posts_the_reason()
    {
        _github.OpenIssuesByRepo[App] = [Issue(1, "Ask")];
        _sorter.Verdicts["Ask"] = SweepVerdict.NeedsOwner;

        await Sweep(repositories: App).RunAsync("manual", CancellationToken.None);

        Assert.Contains("Looks right.", Assert.Single(_github.RepoComments).Body);
    }

    [Fact]
    public async Task The_report_lists_each_needs_owner_issue_with_the_sorters_reason()
    {
        _github.OpenIssuesByRepo[App] = [Issue(1, "Ask"), Issue(2, "Plain")];
        _sorter.Verdicts["Ask"] = SweepVerdict.NeedsOwner;

        var report = await Sweep(repositories: App).RunAsync("manual", CancellationToken.None);

        Assert.Equal(new SweepNeedsYou(App, 1, "Ask", "Looks right.", $"https://github.com/{App}/issues/1"), Assert.Single(report.NeedsYouItems!));
    }

    [Fact]
    public async Task Matching_label_already_present_posts_no_comment()
    {
        _github.OpenIssuesByRepo[App] = [Issue(1, "Ask", labels: SweepLabels.NeedsYou)];
        _sorter.Verdicts["Ask"] = SweepVerdict.NeedsOwner;

        await Sweep(repositories: App).RunAsync("manual", CancellationToken.None);

        Assert.Empty(_github.RepoComments);
    }

    [Fact]
    public async Task A_verdict_that_changes_is_commented()
    {
        _github.OpenIssuesByRepo[App] = [Issue(1, "Ask")];
        _sorter.Verdicts["Ask"] = SweepVerdict.NeedsOwner;
        var sweep = Sweep(repositories: App);
        await sweep.RunAsync("manual", CancellationToken.None);
        _github.OpenIssuesByRepo[App] = [Issue(1, "Ask", "More detail")];
        _sorter.Verdicts["Ask"] = SweepVerdict.Ready;

        await sweep.RunAsync("manual", CancellationToken.None);

        Assert.Equal(2, _github.RepoComments.Count);
    }

    [Fact]
    public async Task A_failure_on_one_issue_does_not_stop_the_rest()
    {
        _github.OpenIssuesByRepo[App] = [Issue(1), Issue(2), Issue(3), Issue(4), Issue(5)];
        _github.SetLabelsFailFor.Add((App, 3));

        var report = await Sweep(repositories: App).RunAsync("manual", CancellationToken.None);

        var row = Assert.Single(report.Repositories);
        Assert.NotNull(row.Problem);
        Assert.DoesNotContain("\n", row.Problem);
        Assert.Equal([1, 2, 4, 5], _github.LabelAdds.Where(a => a.Label == SweepLabels.Ready).Select(a => a.Number).Order());
        Assert.Equal(4, (await _pool.ItemsAsync(null, CancellationToken.None)).Count);
        Assert.Equal(1, _events.Count("chargehand.sweep.problem"));
    }

    [Fact]
    public async Task Issues_over_the_sort_cap_are_counted_as_deferred()
    {
        _github.OpenIssuesByRepo[App] = [.. Enumerable.Range(1, 5).Select(n => Issue(n))];

        var report = await Sweep(2, App).RunAsync("manual", CancellationToken.None);

        Assert.Equal(3, Assert.Single(report.Repositories).Deferred);
    }

    [Fact]
    public async Task An_issue_whose_item_ended_without_a_pull_request_is_not_queued_again_until_it_changes()
    {
        _github.OpenIssuesByRepo[App] = [Issue(1)];
        var sweep = Sweep(200, App);
        await sweep.RunAsync("manual", CancellationToken.None);
        var first = Assert.Single(await _pool.ItemsAsync(null, CancellationToken.None));
        await _pool.DoneAsync([first.Key], "completed", CancellationToken.None);

        await sweep.RunAsync("manual", CancellationToken.None);
        await sweep.RunAsync("manual", CancellationToken.None);

        Assert.Single(await _pool.ItemsAsync(null, CancellationToken.None));
        Assert.Contains((App, 1, "agent:tried"), _github.LabelAdds);
        Assert.DoesNotContain((App, 1, SweepLabels.NeedsYou), _github.LabelAdds);
        Assert.DoesNotContain("needs the owner", Assert.Single(_github.RepoComments, c => c.Body.Contains("edit it to have chargehand try again", StringComparison.Ordinal)).Body);

        _github.OpenIssuesByRepo[App] = [Issue(1, body: "Now with the missing detail.")];
        await sweep.RunAsync("manual", CancellationToken.None);

        Assert.Equal(2, (await _pool.ItemsAsync(null, CancellationToken.None)).Count);
    }

    [Fact]
    public async Task A_tried_issue_that_after_an_edit_needs_the_owner_says_so_in_a_comment()
    {
        var edited = Issue(1, "Ask", labels: "agent:tried");
        var state = new SweepState(Path.Combine(_dir.Path, "sweep.json"));
        await state.PutAsync($"{App}#1", "the hash before the edit", new SortResult(SweepVerdict.NeedsOwner, "M", IssueSweep.AlreadyTried));
        _github.OpenIssuesByRepo[App] = [edited];
        _sorter.Verdicts["Ask"] = SweepVerdict.NeedsOwner;

        await Sweep(repositories: App).RunAsync("manual", CancellationToken.None);

        Assert.Contains((App, 1, SweepLabels.NeedsYou), _github.LabelAdds);
        Assert.Contains((App, 1, "agent:tried"), _github.LabelRemoves);
        Assert.Contains("needs the owner", Assert.Single(_github.RepoComments).Body);
    }

    [Fact]
    public async Task An_issue_an_older_build_left_to_the_owner_as_tried_is_relabelled_without_a_comment()
    {
        var tried = Issue(1);
        var state = new SweepState(Path.Combine(_dir.Path, "sweep.json"));
        await state.PutAsync($"{App}#1", SweepState.Hash(tried), new SortResult(SweepVerdict.NeedsOwner, "M", IssueSweep.AlreadyTried));
        _github.OpenIssuesByRepo[App] = [tried with { Labels = [.. tried.Labels, SweepLabels.NeedsYou] }];

        var report = await Sweep(repositories: App).RunAsync("manual", CancellationToken.None);

        Assert.Contains((App, 1, "agent:tried"), _github.LabelAdds);
        Assert.Contains((App, 1, SweepLabels.NeedsYou), _github.LabelRemoves);
        Assert.Empty(_github.RepoComments);
        Assert.Empty(report!.NeedsYouItems!);
        Assert.Equal((0, 1), (report.Repositories[0].NeedsYou, report.Repositories[0].Tried));
        Assert.Empty(await _pool.ItemsAsync(null, CancellationToken.None));
    }

    [Fact]
    public async Task An_unsorted_answer_writes_nothing_and_is_sorted_again()
    {
        _github.OpenIssuesByRepo[App] = [Issue(1, "Garbled")];
        _sorter.Garbled.Add("Garbled");
        var sweep = Sweep(200, App);

        var report = await sweep.RunAsync("manual", CancellationToken.None);
        await sweep.RunAsync("manual", CancellationToken.None);

        Assert.Equal(1, Assert.Single(report.Repositories).Deferred);
        Assert.Equal(2, _sorter.Calls);
        Assert.Empty(_github.LabelAdds);
        Assert.Empty(_github.RepoComments);
    }

    [Fact]
    public async Task A_fixes_line_with_a_number_too_large_does_not_stop_the_repository()
    {
        _github.OpenIssuesByRepo[App] = [Issue(1)];
        _github.OpenPulls.Add(new ReviewablePull(9, "fix: x", "Fixes #99999999999.", "chargehand[bot]", "abc1234", false, "chargehand/run-1"));

        var report = await Sweep(200, App).RunAsync("manual", CancellationToken.None);

        Assert.Null(Assert.Single(report.Repositories).Problem);
        Assert.Single(await _pool.ItemsAsync(null, CancellationToken.None));
    }

    private sealed class NoStarter : IPoolStarter
    {
        public Task<string?> StartAsync(PoolStartRequest request, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    private sealed class FakeSorter : ISweepSorter
    {
        public int Calls { get; private set; }

        public Dictionary<string, SweepVerdict> Verdicts { get; } = [];

        public HashSet<string> Garbled { get; } = [];

        public Task<SortResult> SortAsync(IntakeIssue issue, string repository, string? claudeMd, CancellationToken ct)
        {
            Calls++;
            if (Garbled.Contains(issue.Title))
                return Task.FromResult(ModelSweepSorter.Unsorted);
            return Task.FromResult(new SortResult(Verdicts.GetValueOrDefault(issue.Title, SweepVerdict.Ready), "M", "Looks right."));
        }
    }

    private sealed class FakeSplitter : IEpicSplitter
    {
        public int Calls { get; private set; }

        public Task<int> SplitAsync(string repository, IntakeIssue epic, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(3);
        }
    }

    private sealed class FakeEvents : IEventLog
    {
        private readonly List<NewEvent> _all = [];

        public EventSignal Signal { get; } = new();

        public int Count(string type) => _all.Count(e => e.Type == type);

        public Task<IReadOnlyList<long>> AppendAsync(IReadOnlyList<NewEvent> batch, CancellationToken ct)
        {
            _all.AddRange(batch);
            return Task.FromResult<IReadOnlyList<long>>([.. batch.Select((_, i) => (long)i)]);
        }

        public Task<IReadOnlyList<StoredEvent>> ReadAsync(EventFilter filter, CancellationToken ct) => Task.FromResult<IReadOnlyList<StoredEvent>>([]);
    }
}
