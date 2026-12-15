using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Handover.Api;
using Chargehand.Tests;
using static Chargehand.Modules.Handover.Tests.HandoverTests;

namespace Chargehand.Modules.Handover.Tests;

using Handover = Chargehand.Modules.Handover.Api.Handover;

/// <summary>Issue 1305: the handover announces that its tests started (the pool frees the worker's model slot on it) and gives them an allowance from the repository's history.</summary>
public class HandoverVerifyTimingTests
{
    private static string HistoryFile() => Path.Combine(Directory.CreateTempSubdirectory("chargehand-timing-").FullName, "history");

    [Fact]
    public async Task The_tests_get_the_allowance_the_repositorys_earlier_passes_give()
    {
        using var f = new Fixture();
        var timing = new VerifyTiming(HistoryFile(), () => new LoadReading(0, 4));
        foreach (var seconds in new[] { 40, 50, 60 })
            timing.Record(f.Input().RemoteUrl, TimeSpan.FromSeconds(seconds));
        var verifier = new FakeVerifier();

        var outcome = await new Handover(verifier, new FakePullRequests(), timing: timing).RunAsync(f.Input(), default);

        Assert.Equal(HandoverStatus.Pushed, outcome.Status);
        Assert.Equal(TimeSpan.FromSeconds(80), Assert.Single(verifier.Calls).Timeout);
    }

    [Fact]
    public async Task A_repository_with_no_history_gets_its_allowance_from_the_host_and_a_pass_adds_to_the_history()
    {
        using var f = new Fixture();
        var timing = new VerifyTiming(HistoryFile(), () => new LoadReading(0, 2));
        var verifier = new FakeVerifier();
        var handover = new Handover(verifier, new FakePullRequests(), timing: timing);

        await handover.RunAsync(f.Input(), default);
        Assert.Equal(TimeSpan.FromMinutes(2), verifier.Calls[0].Timeout);

        // The fake verifier's pass took 3 seconds; with that one sample the next allowance is double it.
        Assert.Equal(TimeSpan.FromSeconds(6), timing.For(f.Input().RemoteUrl));
    }

    [Fact]
    public async Task A_failed_run_adds_nothing_to_the_history()
    {
        using var f = new Fixture();
        var timing = new VerifyTiming(HistoryFile(), () => new LoadReading(0, 2));

        await new Handover(new FakeVerifier(exit: 1), new FakePullRequests(), timing: timing).RunAsync(f.Input(), default);

        Assert.Equal(TimeSpan.FromMinutes(2), timing.For(f.Input().RemoteUrl));
    }

    [Fact]
    public async Task The_start_of_the_tests_is_announced_before_they_run()
    {
        using var f = new Fixture();
        List<HandoverEvent> seen = [];
        var verifier = new FakeVerifier();
        var announced = -1;

        await new Handover(verifier, new FakePullRequests()).RunAsync(f.Input(with: i => i with { Report = e => { seen.Add(e); if (e.Kind == RunEventKind.VerifyStarted) announced = verifier.Calls.Count; } }), default);

        Assert.Equal(0, announced);
        Assert.Equal([RunEventKind.VerifyStarted, RunEventKind.VerifyFinished], seen.Take(2).Select(e => e.Kind));
    }
}
