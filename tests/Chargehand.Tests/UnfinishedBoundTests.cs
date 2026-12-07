using Chargehand.Kernel;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

/// <summary>Spec check A4: how many unfinished runs the server holds comes from its live memory, never from a number (ADR 0106).</summary>
public sealed class UnfinishedBoundTests
{
    private sealed class Memory(long used, long limit) : IMemoryProbe
    {
        public long Used { get; set; } = used;

        public MemoryReading? Read() => limit < 0 ? null : new MemoryReading(Used, limit);
    }

    private static RunService Service(TempDir dir, ScriptedRuntime runtime, IMemoryProbe memory) =>
        new(Runs.Orchestrator(runtime, dir.Path, new JsonlRunLog(Path.Combine(dir.Path, "log.jsonl"))),
            Repo.Path("presets"), CancellationToken.None, governor: QuietLoad.Governor(), memory: memory);

    [Fact]
    public async Task Twenty_five_top_level_runs_are_accepted_while_memory_has_room()
    {
        using var dir = new TempDir();
        var runtime = new ScriptedRuntime(Runs.DraftReply) { Hold = new TaskCompletionSource() };
        await using var runs = Service(dir, runtime, new Memory(100_000, 1_000_000_000));
        try
        {
            var started = Enumerable.Range(0, 25).Select(_ => runs.Start(Runs.DraftRequest())).ToList();
            Assert.All(started, Assert.NotNull);
        }
        finally
        {
            runtime.Hold.TrySetResult();
        }
    }

    [Fact]
    public async Task A_probe_with_no_room_refuses_the_run()
    {
        using var dir = new TempDir();
        var runtime = new ScriptedRuntime(Runs.DraftReply) { Hold = new TaskCompletionSource() };
        await using var runs = Service(dir, runtime, new Memory(1_000, 1_000));
        try
        {
            Assert.Null(runs.Start(Runs.DraftRequest()));
        }
        finally
        {
            runtime.Hold.TrySetResult();
        }
    }

    [Fact]
    public async Task The_bound_follows_the_reading()
    {
        using var dir = new TempDir();
        var runtime = new ScriptedRuntime(Runs.DraftReply) { Hold = new TaskCompletionSource() };
        var memory = new Memory(100_000, 1_000_000);
        await using var runs = Service(dir, runtime, memory);
        try
        {
            var roomy = runs.UnfinishedBound();
            memory.Used = 900_000;
            var tight = runs.UnfinishedBound();
            Assert.True(roomy > tight, $"{roomy} should exceed {tight}");
            memory.Used = 1_000_000;
            Assert.Equal(0, runs.UnfinishedBound());
        }
        finally
        {
            runtime.Hold.TrySetResult();
        }
    }

    [Fact]
    public void Without_a_memory_reading_the_bound_grows_with_the_runs_finished()
    {
        Assert.Equal(1, RoomBound.Derive(null, 0, 0));
        Assert.Equal(4, RoomBound.Derive(null, 1, 2));
        Assert.True(RoomBound.Derive(null, 0, 9) > RoomBound.Derive(null, 0, 3));
    }

    [Fact]
    public void Held_runs_count_in_the_bound_and_room_buys_more()
    {
        var room = RoomBound.Derive(new MemoryReading(200, 1_000), 1, 0);
        Assert.Equal(1 + 800 / 100, room);
    }
}
