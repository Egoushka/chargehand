using System.Net;
using Chargehand.Config;
using Chargehand.Contracts;
using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Runtimes.OpenCode.Api;

namespace Chargehand.Tests;

/// <summary>ADR 0104 through a run: the ledger row per call with its reason, the brief, and a rate-limited model skipped by the next run.</summary>
public class FreeDrainRunTests
{
    private const string List = """
        [[model]]
        id = "zen/alpha-free"
        tier = "private"
        tasks = { mechanical = "good" }

        [[model]]
        id = "zen/beta-free"
        tier = "private"
        tasks = { mechanical = "ok" }
        """;

    private sealed record Rig(Orchestrator Orchestrator, ScriptedRuntime Paid, ScriptedRuntime Free, RunRequest Request, string Ledger);

    private static Rig Build(TempDir root, string preset = "cheap", string? quality = null)
    {
        var listFile = Path.Combine(root.Path, "free-models.toml");
        File.WriteAllText(listFile, List);
        var ledger = Path.Combine(root.Path, "calls.jsonl");
        var repo = Runs.GitRepo(root.Path);
        var settings = new FreeFirstSettings(listFile, null, ["zen"], LedgerFile: ledger, QualityPresets: quality is null ? null : [quality]);
        var profile = Runs.Profile(root.Path) with { FreeFirst = settings };
        var paid = new ScriptedRuntime(Runs.WorkerReply);
        var free = new ScriptedRuntime(Runs.WorkerReply);
        var gate = new FreeFirstGate(profile, settings, new PublicFreePoolTests.FakeVisibility(_ => RepositoryVisibility.Private), free);
        var orchestrator = new Orchestrator(profile, paid, "2.0.16", Repo.Root, new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")), new Dictionary<string, int>(), freeFirst: gate);
        var request = Runs.CheapRequest(repo);
        return new(orchestrator, paid, free, request with { Context = request.Context with { Preset = preset } }, ledger);
    }

    private static OpenCodeException RateLimit() => new(HttpStatusCode.ServiceUnavailable, "ServiceUnavailableError", "Rate limit exceeded");

    private static List<System.Text.Json.JsonElement> Rows(Rig rig) =>
        [.. File.ReadAllLines(rig.Ledger).Select(l => System.Text.Json.JsonDocument.Parse(l).RootElement)];

    [Fact]
    public async Task A_free_run_writes_one_first_try_row_for_its_run()
    {
        using var root = new TempDir();
        var rig = Build(root);

        await rig.Orchestrator.RunAsync(rig.Request, CancellationToken.None, "run-1");

        var row = Assert.Single(Rows(rig));
        Assert.Equal(("free", "first-try", "run-1", "zen/alpha-free", "used"), (row.GetProperty("kind").GetString(), row.GetProperty("reason").GetString(), row.GetProperty("consumer").GetString(), row.GetProperty("model").GetString(), row.GetProperty("outcome").GetString()));
    }

    [Fact]
    public async Task Rate_limited_free_models_then_paid_each_leave_a_row_with_the_right_reason()
    {
        using var root = new TempDir();
        var rig = Build(root);
        rig.Free.GenerateFailures.Enqueue(RateLimit());
        rig.Free.GenerateFailures.Enqueue(RateLimit());

        await rig.Orchestrator.RunAsync(rig.Request, CancellationToken.None, "run-2");

        Assert.Equal([("free", "first-try", "failed"), ("free", "fallback", "failed"), ("paid", "free-failed", "used")],
            Rows(rig).Select(r => (r.GetProperty("kind").GetString(), r.GetProperty("reason").GetString(), r.GetProperty("outcome").GetString())));
    }

    [Fact]
    public async Task The_next_run_skips_models_that_hit_their_limit_and_goes_paid_as_all_exhausted()
    {
        using var root = new TempDir();
        var rig = Build(root);
        rig.Free.GenerateFailures.Enqueue(RateLimit());
        rig.Free.GenerateFailures.Enqueue(RateLimit());
        await rig.Orchestrator.RunAsync(rig.Request, CancellationToken.None, "run-3");
        var freeCalls = rig.Free.Created.Count;

        await rig.Orchestrator.RunAsync(rig.Request, CancellationToken.None, "run-4");

        Assert.Equal(freeCalls, rig.Free.Created.Count);
        var last = Rows(rig).Last();
        Assert.Equal(("paid", "all-exhausted", "run-4"), (last.GetProperty("kind").GetString(), last.GetProperty("reason").GetString(), last.GetProperty("consumer").GetString()));
    }

    [Fact]
    public async Task A_quality_preset_goes_paid_with_its_reason()
    {
        using var root = new TempDir();
        var rig = Build(root, quality: "cheap");

        await rig.Orchestrator.RunAsync(rig.Request, CancellationToken.None, "run-5");

        Assert.Empty(rig.Free.Created);
        Assert.Equal("quality-class", Rows(rig).Single().GetProperty("reason").GetString());
    }
}
