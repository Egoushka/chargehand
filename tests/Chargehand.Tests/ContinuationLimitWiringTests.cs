using System.Text.RegularExpressions;
using Chargehand.Config;
using Chargehand.Contracts;
using Chargehand.Driven;
using Chargehand.Modules.Oversight.Api;
using Chargehand.Modules.Sessions.Api;
using Chargehand.Modules.Tasks.Api;

namespace Chargehand.Tests;

/// <summary>Spec check A4 for the continuation limit: a run derives it from the learning records, an explicit profile value wins, and with no records it is the preset's 2. The sessions are scripted and
/// always stop with a new commit, so the number of sessions that start is the limit plus one.</summary>
public sealed partial class ContinuationLimitWiringTests
{
    private const string Commit = "abc1234def5678abc1234def5678abc1234def56";

    private static string Token(TaskGrant g) => $"tok-{g.RunId}";

    private static RunRequest One() =>
        new("request/v1", "Run the tasks.", new RequestContext(false, "driven", Repository: new RepositoryRef("/srv/repo", Commit)),
            Driven: new RequestDriven([new DrivenTask("t1", Goal: "one")], MaxParallel: 1, MaxTokensTotal: 10_000_000, MaxUsdTotal: 5m));

    /// <summary>Stopped by the turn limit with one more commit than the session before, so only the limit ends the chain.</summary>
    private static SessionOutcome Stalls(string goal) =>
        new(SessionStatus.Stalled, "turn_limit", 80, 1000, 200, 4000, null, 0, [], true, Commits: 3 + (OfContinuation().Match(goal) is { Success: true } m ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0));

    [GeneratedRegex(@"Continuation (\d+) of")]
    private static partial Regex OfContinuation();

    private static LearningRecord Past(int continuations, string outcome, string? stop) =>
        LearningTests.Record($"run-{Guid.NewGuid():N}", outcome: outcome, at: DateTimeOffset.UtcNow.AddHours(-1)) with
        {
            Spend = new LearningSpend(1m, false, 10, 5, 0, 0, 3, continuations),
            StopReason = stop ?? "completed",
        };

    private static IEnumerable<LearningRecord> Many(int count, int continuations, string outcome = LearningOutcome.Completed, string? stop = null) =>
        Enumerable.Range(0, count).Select(_ => Past(continuations, outcome, stop));

    private static async Task<JsonlLearningStore> StoreWith(TempDir dir, IEnumerable<LearningRecord> records)
    {
        var store = new JsonlLearningStore(Path.Combine(dir.Path, "learning.jsonl"));
        foreach (var record in records)
            await store.AppendAsync(record, default);
        return store;
    }

    private static async Task<(int Sessions, string Last)> Sessions(IEnumerable<LearningRecord>? records, DrivenLimits? limits = null)
    {
        using var dir = new TempDir();
        using var rig = new DrivenRunTests.Rig(learning: records is null ? null : await StoreWith(dir, records), limits: limits, outcomes: (_, goal) => Stalls(goal));
        await rig.Run.RunAsync(One(), "run-batch-l", Token, default);
        return (rig.Engine.Started.Count, rig.Volumes.Tasks[^1].Goal);
    }

    [Fact]
    public async Task Two_record_sets_give_two_limits_and_the_prompt_names_each()
    {
        var paid = await Sessions([.. Many(3, 1), .. Many(3, 2)]);
        var failed = await Sessions([.. Many(4, 1, LearningOutcome.Failed, "no_progress"), .. Many(3, 2, LearningOutcome.Failed, "no_progress"), .. Many(1, 1)]);

        Assert.Equal(4, paid.Sessions);
        Assert.Contains("Continuation 3 of 3.", paid.Last, StringComparison.Ordinal);
        Assert.Equal(2, failed.Sessions);
        Assert.Contains("Continuation 1 of 1.", failed.Last, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tasks_the_limit_cut_off_do_not_lower_it()
    {
        var (count, last) = await Sessions(Many(11, 1, LearningOutcome.Partial, Governor.CheckpointContext));

        Assert.Equal(3, count);
        Assert.Contains("Continuation 2 of 2.", last, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_records_or_a_store_the_limit_is_the_presets_2()
    {
        foreach (var records in new IEnumerable<LearningRecord>?[] { null, [] })
        {
            var (count, last) = await Sessions(records);
            Assert.Equal(3, count);
            Assert.Contains("Continuation 2 of 2.", last, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_value_the_profile_sets_wins_over_the_records()
    {
        List<LearningRecord> paid = [.. Many(3, 1), .. Many(3, 2)];
        var (count, last) = await Sessions(paid, new DrivenLimits(MaxContinuations: 1));

        Assert.Equal(2, count);
        Assert.Contains("Continuation 1 of 1.", last, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_benchmark_batch_keeps_the_presets_limit_whatever_the_records_say()
    {
        using var dir = new TempDir();
        using var rig = new DrivenRunTests.Rig(learning: await StoreWith(dir, [.. Many(3, 1), .. Many(3, 2)]), outcomes: (_, goal) => Stalls(goal));
        var request = One();
        await rig.Run.RunAsync(request with { Driven = request.Driven! with { Bench = true } }, "run-batch-l", Token, default);

        Assert.Equal(3, rig.Engine.Started.Count);
    }

    [Fact]
    public void The_profile_schema_and_the_validator_name_the_one_ceiling()
    {
        var text = File.ReadAllText(Path.Combine(Repo.Root, "profiles", "profile.schema.json"));
        var max = int.Parse(Regex.Match(text, "\"max_continuations\": \\{[^}]*\"maximum\": (\\d+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(ContinuationHistory.Ceiling, max);
        new DrivenLimits(MaxContinuations: ContinuationHistory.Ceiling).Validate();
        Assert.Throws<Chargehand.Kernel.ChargehandException>(() => new DrivenLimits(MaxContinuations: ContinuationHistory.Ceiling + 1).Validate());
    }

    [Fact]
    public void An_explicit_max_continuations_pins_the_preset_and_a_left_out_one_does_not()
    {
        Assert.False(new DrivenPreset().MaxContinuationsPinned);
        Assert.False(new DrivenLimits(MaxMinutes: 5).Apply(new DrivenPreset()).MaxContinuationsPinned);
        var pinned = new DrivenLimits(MaxContinuations: 2).Apply(new DrivenPreset());
        Assert.True(pinned.MaxContinuationsPinned);
        Assert.Equal(2, pinned.MaxContinuations);
    }
}
