using System.Text.Json;
using Chargehand.Config;
using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Batches.Api;
using Chargehand.Modules.Intake.Api;
using Chargehand.Modules.Pool.Api;
using Chargehand.Modules.Tasks.Api;
using Chargehand.Server;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Chargehand.Tests;

/// <summary>The task pool's server side (ADR 0099): the MCP tool "enqueue", the profile key <c>http.pool</c> and the goal a pool worker gets.</summary>
public class PoolServerTests
{
    private static Dictionary<string, JsonElement> Args(string json) =>
        JsonDocument.Parse(json).RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());

    private static PoolItem Item(string key, string title, string body = "do it", int? pullRequest = null) =>
        new(key, EnqueueTool.Name, "owner/repo", "docs", title, body, 0, pullRequest, DateTimeOffset.UnixEpoch, PoolStatus.Claimed, "w1", null, null, null);

    private static PoolStartRequest Start(ResumeCard? card, params PoolItem[] items) => new(new PoolScope("owner/repo", "docs"), "w1", items, card);

    internal static async Task<McpClient> Connect(TestServer s, string bearer) =>
        await McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri(s.BaseAddress, "/v1/mcp"),
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {bearer}" },
            }),
            new McpClientOptions { ProtocolVersion = "2026-07-28", DiscoverProbeTimeout = TimeSpan.FromSeconds(60) });

    internal static Task<TestServer> StartWithPool(IReadOnlyList<AccountSettings>? accounts = null) =>
        TestServer.StartAsync(new ScriptedRuntime(Runs.DraftReply), accounts: accounts,
            tweak: (root, settings) => settings with
            {
                Pool = new TaskPoolSettings(Database: Path.Combine(root, "pool.db")),
                Profile = (settings.Profile ?? Runs.Profile(root)) with
                {
                    Automation = new AutomationSettings(new AutomationGitHub(new Dictionary<string, AutomationRepository> { ["owner/repo"] = new(root), ["owner/other"] = new(root) })),
                },
            });

    private static Dictionary<string, object?> CancelArgs(string? reason, params string[] keys)
    {
        var args = new Dictionary<string, object?> { ["keys"] = keys.ToList() };
        if (reason is not null)
            args["reason"] = reason;
        return args;
    }

    private static Dictionary<string, object?> Enqueue(string repository = "owner/repo", string title = "T", string body = "B") =>
        new() { ["repository"] = repository, ["area"] = "docs", ["title"] = title, ["body"] = body };

    private static ResultContract Result(ResultStatus status, long tokens, ErrorCode? error = null, string summary = "wrote the intro") =>
        new("result/v1", "run-1", "driven", "trace", new PromptChain([], new AsSent("claude-code/1", "driven", "batch", "2026-10-13")), status, summary, [], [], [], [], 0.5,
            new Usage(tokens, 0, 0, 0, null), error is { } code ? new ResultError(code, "stopped", false) : null);

    private static string Text(CallToolResult call) => string.Join(" | ", call.Content.OfType<TextContentBlock>().Select(c => c.Text));

    [Fact]
    public void Read_takes_the_arguments_and_tags_the_source()
    {
        var request = EnqueueTool.Read(Args("""{"repository":"owner/repo","area":"docs","title":"T","body":"B","priority":7,"pull_request":12}""")) ?? throw new InvalidOperationException("null");

        Assert.Equal(("owner/repo", "docs", "T", "B", 7, (int?)12, "enqueue"),
            (request.Repository, request.Area, request.Title, request.Body, request.Priority, request.PullRequest, request.Source));
    }

    [Fact]
    public void Read_defaults_priority_to_zero_and_allows_json_null()
    {
        var request = EnqueueTool.Read(Args("""{"repository":"owner/repo","area":null,"title":"T","body":"B","pull_request":null}""")) ?? throw new InvalidOperationException("null");

        Assert.Equal((0, (int?)null, (string?)null), (request.Priority, request.PullRequest, request.Area));
    }

    [Theory]
    [InlineData("""{"repository":1,"area":"a","title":"t","body":"b"}""")]
    [InlineData("""{"repository":"o/r","area":["a"],"title":"t","body":"b"}""")]
    [InlineData("""{"repository":"o/r","area":"a","title":true,"body":"b"}""")]
    [InlineData("""{"repository":"o/r","area":"a","title":"t","body":{}}""")]
    [InlineData("""{"repository":"o/r","area":"a","title":"t","body":"b","priority":"1"}""")]
    [InlineData("""{"repository":"o/r","area":"a","title":"t","body":"b","pull_request":"12"}""")]
    public void Read_refuses_an_argument_of_the_wrong_kind(string json) => Assert.Null(EnqueueTool.Read(Args(json)));

    [Theory]
    [InlineData("""{"priority":3000000000}""")]
    [InlineData("""{"priority":1.5}""")]
    [InlineData("""{"pull_request":-3000000000}""")]
    public void Read_turns_a_number_outside_int32_into_minus_one_so_the_pool_refuses_it(string json)
    {
        var request = EnqueueTool.Read(Args(json)) ?? throw new InvalidOperationException("null");

        Assert.Contains(-1, new[] { request.Priority, request.PullRequest ?? 0 });
        Assert.NotNull(request with { Repository = "owner/repo", Area = "docs", Title = "T", Body = "B" } is { } r ? r.Validate() : null);
    }

    [Fact]
    public void One_item_is_its_own_title()
    {
        Assert.Equal("Fix the README", PoolRunStarter.Title(Start(null, Item("k1", "Fix the README"))));
    }

    [Fact]
    public void Several_items_title_by_area_first_item_and_count()
    {
        Assert.Equal("docs: First (+2)", PoolRunStarter.Title(Start(null, Item("k1", "First"), Item("k2", "Second"), Item("k3", "Third"))));
    }

    [Fact]
    public void A_title_is_one_line_cut_to_72_characters()
    {
        var title = PoolRunStarter.Title(Start(null, Item("k1", "line one\nline two " + new string('x', 100))));

        Assert.Equal(72, title.Length);
        Assert.Equal("line one line two " + new string('x', 53) + "…", title);
    }

    [Fact]
    public void The_goal_lists_items_in_order_with_their_pull_request_and_the_card()
    {
        var goal = PoolRunStarter.Goal(Start(new ResumeCard("wrote intro", "write usage", "token ceiling"),
            Item("k1", "Intro", "Write the intro."), Item("k2", "Usage", "Write usage.", pullRequest: 41)));

        Assert.Equal(
            "Work through these items of the area 'docs' in order, in one branch. Each item is a task from the owner's queue.\n"
            + "Worker id: w1. To wait on a condition instead of keeping the session open, call the wait tool with this worker id and the item key.\n"
            + "\nAn earlier worker on this area stopped at its token ceiling. Its card:\n"
            + "- Done: wrote intro\n- Left: write usage\n- Stopped: token ceiling\n"
            + "\n## 1. Intro\nItem key: k1\nWrite the intro.\n"
            + "\n## 2. Usage\nItem key: k2\nPull request #41\nWrite usage.\n",
            goal);
    }

    [Fact]
    public void The_profile_reads_http_pool_in_snake_case()
    {
        using var dir = new TempDir();
        var profile = Profile.Load(dir.Write("p.json",
            """{"schema":"profile/v1","http":{"api_key_secret":"k","pool":{"worker_tokens":90000,"max_open_decisions":2,"database":"q.db","max_batch_bytes":4096,"max_queued":7,"peak_windows":[{"weekdays":[1,2,3,4,5],"start_hour_utc":1,"end_hour_utc":4},{"weekdays":[1,2,3,4,5],"start_hour_utc":6,"end_hour_utc":10}]}}}"""));

        var pool = profile.Http!.Pool!;
        Assert.Equal(new TaskPoolSettings(90_000, 2, "q.db", 4096, 7), pool with { PeakWindows = null });
        Assert.Equal([(1, 4, "1,2,3,4,5"), (6, 10, "1,2,3,4,5")], pool.PeakWindows!.Select(w => (w.StartHourUtc, w.EndHourUtc, string.Join(',', w.Weekdays!))));
    }

    [Fact]
    public void An_invalid_peak_window_refuses_the_profile()
    {
        using var dir = new TempDir();
        var e = Assert.Throws<ChargehandException>(() => Profile.Load(dir.Write("p.json",
            """{"schema":"profile/v1","http":{"api_key_secret":"k","pool":{"peak_windows":[{"weekdays":[8],"start_hour_utc":6,"end_hour_utc":4}]}}}""")));

        Assert.Equal("http.pool: peak_windows[0]: weekdays must be 1 (Monday) to 7 (Sunday); peak_windows[0]: start_hour_utc must be before end_hour_utc", e.Message);
    }

    [Fact]
    public async Task With_the_pool_off_enqueue_is_not_listed()
    {
        await using var s = await TestServer.StartAsync(new ScriptedRuntime(Runs.DraftReply));
        await using var client = await Connect(s, TestServer.Key);

        Assert.DoesNotContain(EnqueueTool.Name, (await client.ListToolsAsync()).Select(t => t.Name));
    }

    [Fact]
    public async Task The_owner_enqueues_and_gets_a_key_and_position()
    {
        await using var s = await StartWithPool();
        await using var client = await Connect(s, TestServer.Key);
        Assert.Contains(EnqueueTool.Name, (await client.ListToolsAsync()).Select(t => t.Name));

        var call = await client.CallToolAsync(EnqueueTool.Name, new Dictionary<string, object?> { ["repository"] = "owner/repo", ["area"] = "docs", ["title"] = "Fix it", ["body"] = "Fix the typo." });

        Assert.True(call.IsError != true, Text(call));
        var reply = JsonDocument.Parse(Text(call)).RootElement;
        Assert.Equal(("owner/repo", "docs", 1), (reply.GetProperty("repository").GetString(), reply.GetProperty("area").GetString(), reply.GetProperty("position").GetInt32()));
        Assert.False(string.IsNullOrEmpty(reply.GetProperty("key").GetString()));
    }

    [Fact]
    public async Task The_listed_input_schema_is_the_published_enqueue_v1()
    {
        await using var s = await StartWithPool();
        await using var client = await Connect(s, TestServer.Key);

        var tool = (await client.ListToolsAsync()).Single(t => t.Name == EnqueueTool.Name);

        var published = JsonDocument.Parse(File.ReadAllText(Repo.Path("schemas/enqueue/v1/enqueue.schema.json"))).RootElement;
        Assert.True(JsonElement.DeepEquals(published, tool.ProtocolTool.InputSchema), tool.ProtocolTool.InputSchema.GetRawText());
    }

    [Fact]
    public async Task An_account_key_may_not_enqueue()
    {
        await using var s = await StartWithPool(accounts: [new("bare")]);
        await using var client = await Connect(s, s.Keys.Create("bare", null).Key);

        var call = await client.CallToolAsync(EnqueueTool.Name, new Dictionary<string, object?> { ["repository"] = "owner/repo", ["area"] = "docs", ["title"] = "T", ["body"] = "B" });

        Assert.True(call.IsError);
        Assert.StartsWith("forbidden:", Text(call), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_argument_of_the_wrong_kind_is_invalid()
    {
        await using var s = await StartWithPool();
        await using var client = await Connect(s, TestServer.Key);

        var call = await client.CallToolAsync(EnqueueTool.Name, new Dictionary<string, object?> { ["repository"] = "owner/repo", ["area"] = "docs", ["title"] = "T", ["body"] = "B", ["priority"] = "high" });

        Assert.True(call.IsError);
        Assert.StartsWith("invalid:", Text(call), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sessions_run_token_may_not_enqueue_though_it_acts_for_the_owner()
    {
        await using var s = await StartWithPool();
        var token = s.Tokens.Issue(new RunTokenClaims("run-parent", s.WorkerRoot, "0000000", null, null, DateTimeOffset.UtcNow.AddHours(1)), DateTimeOffset.UtcNow);
        await using var client = await Connect(s, token);

        var call = await client.CallToolAsync(EnqueueTool.Name, Enqueue());

        Assert.True(call.IsError);
        Assert.StartsWith("forbidden:", Text(call), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_wait_tool_is_listed_with_the_pool_and_refuses_a_worker_that_holds_nothing()
    {
        await using var s = await StartWithPool();
        await using var client = await Connect(s, TestServer.Key);
        Assert.Contains(WaitTool.Name, (await client.ListToolsAsync()).Select(t => t.Name));

        var stranger = await client.CallToolAsync(WaitTool.Name, new Dictionary<string, object?> { ["worker"] = "w-none", ["item"] = "k1", ["kind"] = "pr", ["key"] = "owner/repo#7 merged", ["done"] = "d", ["left"] = "l" });
        var legacy = await client.CallToolAsync(WaitTool.Name, new Dictionary<string, object?> { ["worker"] = "w-none", ["item"] = "k1", ["kind"] = "merge", ["key"] = "owner/repo#7", ["done"] = "d", ["left"] = "l" });
        var unwatched = await client.CallToolAsync(WaitTool.Name, new Dictionary<string, object?> { ["worker"] = "w-none", ["item"] = "k1", ["kind"] = "deploy", ["key"] = "x", ["done"] = "d", ["left"] = "l" });
        var incomplete = await client.CallToolAsync(WaitTool.Name, new Dictionary<string, object?> { ["worker"] = "w-none" });

        Assert.StartsWith("not_held:", Text(stranger), StringComparison.Ordinal);
        Assert.StartsWith("not_held:", Text(legacy), StringComparison.Ordinal);
        Assert.StartsWith("no_probe:", Text(unwatched), StringComparison.Ordinal);
        Assert.StartsWith("invalid:", Text(incomplete), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sessions_run_token_may_put_only_its_own_workers_item_to_wait()
    {
        await using var s = await StartWithPool();
        await using var owner = await Connect(s, TestServer.Key);
        var held = JsonDocument.Parse(Text(await owner.CallToolAsync(EnqueueTool.Name, new Dictionary<string, object?> { ["repository"] = "owner/repo", ["area"] = "api", ["title"] = "two", ["body"] = "b" }))).RootElement.GetProperty("key").GetString()!;
        using (var store = SqlitePoolStore.Open(Path.Combine(s.WorkerRoot, "pool.db")))
            await store.StartWorkerAsync(new PoolScope("owner/repo", "api"), "w-held", 1 << 20, DateTimeOffset.UtcNow, CancellationToken.None);
        var own = s.Tokens.Issue(new RunTokenClaims("run-parent", s.WorkerRoot, "0000000", null, null, DateTimeOffset.UtcNow.AddHours(1), Worker: "w-held"), DateTimeOffset.UtcNow);
        var other = s.Tokens.Issue(new RunTokenClaims("run-other", s.WorkerRoot, "0000000", null, null, DateTimeOffset.UtcNow.AddHours(1), Worker: "w-other"), DateTimeOffset.UtcNow);

        await using var allowed = await Connect(s, own);
        var waiting = await allowed.CallToolAsync(WaitTool.Name, new Dictionary<string, object?> { ["worker"] = "w-held", ["item"] = held, ["kind"] = "pr", ["key"] = "owner/repo#7 merged", ["done"] = "d", ["left"] = "l" });
        var wrongWorker = await allowed.CallToolAsync(WaitTool.Name, new Dictionary<string, object?> { ["worker"] = "w-other", ["item"] = held, ["kind"] = "pr", ["key"] = "owner/repo#7 merged", ["done"] = "d", ["left"] = "l" });

        await using var stranger = await Connect(s, other);
        var wrongToken = await stranger.CallToolAsync(WaitTool.Name, new Dictionary<string, object?> { ["worker"] = "w-held", ["item"] = held, ["kind"] = "pr", ["key"] = "owner/repo#7 merged", ["done"] = "d", ["left"] = "l" });

        Assert.True(waiting.IsError != true, Text(waiting));
        Assert.Equal("waiting", Text(waiting));
        using (var store = SqlitePoolStore.Open(Path.Combine(s.WorkerRoot, "pool.db")))
            Assert.Equal(held, Assert.Single(await store.WaitingAsync(CancellationToken.None)).Item.Key);
        Assert.True(wrongWorker.IsError);
        Assert.Equal("forbidden: a run token may wait only for its own pool worker", Text(wrongWorker));
        Assert.True(wrongToken.IsError);
        Assert.Equal("forbidden: a run token may wait only for its own pool worker", Text(wrongToken));
    }

    [Fact]
    public async Task The_cancel_tool_is_listed_with_the_pool_cancels_a_queued_item_and_refuses_one_a_worker_holds()
    {
        await using var s = await StartWithPool();
        await using var client = await Connect(s, TestServer.Key);
        Assert.Contains(CancelTool.Name, (await client.ListToolsAsync()).Select(t => t.Name));
        var queued = JsonDocument.Parse(Text(await client.CallToolAsync(EnqueueTool.Name, Enqueue(repository: "owner/other", title: "one")))).RootElement.GetProperty("key").GetString()!;
        var held = JsonDocument.Parse(Text(await client.CallToolAsync(EnqueueTool.Name, new Dictionary<string, object?> { ["repository"] = "owner/repo", ["area"] = "api", ["title"] = "two", ["body"] = "b" }))).RootElement.GetProperty("key").GetString()!;
        using (var store = SqlitePoolStore.Open(Path.Combine(s.WorkerRoot, "pool.db")))
            await store.StartWorkerAsync(new PoolScope("owner/repo", "api"), "w-held", 1 << 20, DateTimeOffset.UtcNow, CancellationToken.None);

        var ok = await client.CallToolAsync(CancelTool.Name, CancelArgs("not needed", queued));
        var again = await client.CallToolAsync(CancelTool.Name, CancelArgs("not needed", queued));
        var refused = await client.CallToolAsync(CancelTool.Name, CancelArgs("stale", held, "p-nothing"));
        var invalid = await client.CallToolAsync(CancelTool.Name, CancelArgs(null, queued));

        Assert.True(ok.IsError != true, Text(ok));
        Assert.Equal($"{queued}: cancelled", Text(ok));
        Assert.True(again.IsError != true);
        Assert.Equal($"{queued}: already cancelled", Text(again));
        Assert.True(refused.IsError);
        Assert.Equal($"{held}: refused, worker w-held holds it; stop the worker first\np-nothing: unknown item", Text(refused));
        Assert.StartsWith("invalid:", Text(invalid), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sessions_run_token_may_not_cancel_items()
    {
        await using var s = await StartWithPool();
        var token = s.Tokens.Issue(new RunTokenClaims("run-parent", s.WorkerRoot, "0000000", null, null, DateTimeOffset.UtcNow.AddHours(1)), DateTimeOffset.UtcNow);
        await using var client = await Connect(s, token);

        var call = await client.CallToolAsync(CancelTool.Name, CancelArgs("r", "k"));

        Assert.True(call.IsError);
        Assert.StartsWith("forbidden:", Text(call), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sessions_run_token_may_not_put_items_to_wait()
    {
        await using var s = await StartWithPool();
        var token = s.Tokens.Issue(new RunTokenClaims("run-parent", s.WorkerRoot, "0000000", null, null, DateTimeOffset.UtcNow.AddHours(1)), DateTimeOffset.UtcNow);
        await using var client = await Connect(s, token);

        var call = await client.CallToolAsync(WaitTool.Name, new Dictionary<string, object?> { ["worker"] = "w", ["item"] = "k", ["kind"] = "pr", ["key"] = "owner/repo#7 merged", ["done"] = "d", ["left"] = "l" });

        Assert.True(call.IsError);
        Assert.StartsWith("forbidden:", Text(call), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_repository_the_server_does_not_work_on_is_refused_without_quoting_it()
    {
        await using var s = await StartWithPool();
        await using var client = await Connect(s, TestServer.Key);

        var call = await client.CallToolAsync(EnqueueTool.Name, Enqueue(repository: "someone/elsewhere"));

        Assert.True(call.IsError);
        Assert.StartsWith("invalid:", Text(call), StringComparison.Ordinal);
        Assert.DoesNotContain("elsewhere", Text(call), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bad_input_is_refused_through_the_tool_with_stable_codes_and_the_value_is_never_quoted()
    {
        await using var s = await StartWithPool();
        await using var client = await Connect(s, TestServer.Key);
        var secret = "AKIA" + "ABCDEFGHIJKLMNOP";

        var missing = await client.CallToolAsync(EnqueueTool.Name, new Dictionary<string, object?> { ["repository"] = "owner/repo", ["area"] = "docs", ["body"] = "B" });
        var large = await client.CallToolAsync(EnqueueTool.Name, Enqueue(body: new string('b', EnqueueRequest.MaxBodyBytes + 1)));
        var leaked = await client.CallToolAsync(EnqueueTool.Name, Enqueue(body: "use " + secret));

        Assert.Equal(("invalid:", "too_large:", "secret:"),
            (Text(missing)[..8], Text(large)[..10], Text(leaked)[..7]));
        Assert.True(missing.IsError == true && large.IsError == true && leaked.IsError == true);
        Assert.DoesNotContain(secret, Text(leaked), StringComparison.Ordinal);
    }

    /// <summary>A batch result as the batch module builds it: one task, the worker, with the given end.</summary>
    private static ResultContract Batch(TaskState state, ErrorCode? error, long tokens, string? detail = "stopped: the task's cap was exceeded", string? branch = "pool/docs",
        bool cancelled = false) =>
        DrivenResult.BuildBatch("run-1", new string('0', 32), "Pool", new BatchOutcome([new TaskOutcome("w-1", state, "run-t", detail, error, Tokens: tokens, Branch: branch)], null),
            "env", priced: false, "2.1.283", cancelledByCaller: cancelled);

    [Fact]
    public void A_batch_whose_worker_stopped_at_the_token_ceiling_leaves_a_card_for_its_successor()
    {
        var card = PoolRunStarter.Card(Batch(TaskState.Failed, ErrorCode.CostCapReached, 150_000), "w-1", 150_000);

        Assert.Equal(new ResumeCard("Branch pool/docs. stopped: the task's cap was exceeded", "Every item below; check each against the repository before redoing it.",
            "The worker's token ceiling of 150000 tokens."), card);
    }

    [Fact]
    public void A_cards_done_is_cut()
    {
        var card = PoolRunStarter.Card(Batch(TaskState.Failed, ErrorCode.CostCapReached, 10, detail: new string('s', 5000), branch: null), "w-1", 10)!;

        Assert.Equal(new string('s', PoolRunStarter.MaxCardDone - 1) + "…", card.Done);
    }

    [Theory]
    [InlineData(TaskState.Completed, null, 10, "w-1", false)]
    [InlineData(TaskState.Failed, ErrorCode.SessionFailed, 10, "w-1", false)]
    [InlineData(TaskState.Failed, ErrorCode.CostCapReached, 0, "w-1", false)]
    [InlineData(TaskState.Failed, ErrorCode.CostCapReached, 10, "w-other", false)]
    [InlineData(TaskState.Failed, ErrorCode.CostCapReached, 10, "w-1", true)]
    public void Any_other_end_a_stop_with_no_progress_another_workers_row_or_a_cancel_leaves_no_card(TaskState state, ErrorCode? error, long tokens, string worker, bool cancelled) =>
        Assert.Null(PoolRunStarter.Card(Batch(state, error, tokens, cancelled: cancelled), worker, 10));

    [Fact]
    public void A_result_with_no_batch_artifact_leaves_no_card() =>
        Assert.Null(PoolRunStarter.Card(Result(ResultStatus.Failed, 10, ErrorCode.CostCapReached), "w-1", 10));

    [Fact]
    public void Hand_offs_count_the_ceiling_stops_just_before_the_worker_in_its_area_past_refused_and_lost_ones()
    {
        var docs = new PoolScope("owner/repo", "docs");
        var t0 = DateTimeOffset.UnixEpoch;
        PoolWorker W(string id, int minute, string? reason, PoolScope? scope = null, bool released = true) =>
            new(id, scope ?? docs, 0, t0.AddMinutes(minute), released ? t0.AddMinutes(minute + 1) : null, reason);
        var self = W("w-5", 5, null, released: false);
        PoolWorker[] workers = [W("w-1", 1, "ceiling"), W("w-2", 2, "done"), W("w-3", 3, "ceiling"), W("w-x", 3, "ceiling", new PoolScope("owner/repo", "pool")),
            W("w-r", 3, "starter"), W("w-4", 4, "ceiling"), W("w-l", 4, "lost"), self];

        Assert.Equal(2, PoolRunStarter.HandOffs(workers, self));
    }

    [Fact]
    public void After_a_restart_a_worker_whose_batch_was_resumed_stays_and_the_rest_do_not()
    {
        var scope = new PoolScope("owner/repo", "docs");
        PoolWorker Worker(string id, DateTimeOffset? released = null) => new(id, scope, 0, DateTimeOffset.UnixEpoch, released, released is null ? null : "done");
        using var resumed = new RunHandle("run-1", CancellationToken.None) { IsBatch = true, ResumedTasks = ["w-live", "w-released"] };
        using var fresh = new RunHandle("run-2", CancellationToken.None);

        var found = PoolRunStarter.Resumed([resumed, fresh], [Worker("w-live"), Worker("w-gone"), Worker("w-released", DateTimeOffset.UnixEpoch)]);

        Assert.Equal(("run-1", "w-live"), Assert.Single(found.Select(f => (f.RunId, f.Worker.Id))));
    }
}
