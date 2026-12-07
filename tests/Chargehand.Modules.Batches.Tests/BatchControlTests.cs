using Chargehand.Modules.Batches.Api;

namespace Chargehand.Modules.Batches.Tests;

/// <summary>What <see cref="BatchControl"/> keeps of an operator's cancel (ADR 0063, ADR 0107).</summary>
public class BatchControlTests
{
    [Fact]
    public async Task A_cancel_of_a_running_task_is_kept_before_its_session_is_cancelled()
    {
        var control = new BatchControl();
        using var cts = new CancellationTokenSource();
        var seen = new List<string>();
        control.Started("t1", cts);
        control.Keep((id, running) =>
        {
            seen.Add($"{id} running={running} cancelled={cts.IsCancellationRequested}");
            return Task.CompletedTask;
        });

        Assert.True(await control.CancelTaskAsync("t1", _ => true));

        Assert.Equal(["t1 running=True cancelled=False"], seen);
        Assert.True(cts.IsCancellationRequested);
        Assert.True(control.IsCancelled("t1"));
    }

    [Fact]
    public async Task A_second_cancel_of_the_same_task_is_kept_once()
    {
        var control = new BatchControl();
        using var cts = new CancellationTokenSource();
        var kept = 0;
        control.Started("t1", cts);
        control.Keep((_, _) =>
        {
            kept++;
            return Task.CompletedTask;
        });

        await control.CancelTaskAsync("t1", _ => true);
        await control.CancelTaskAsync("t1", _ => true);

        Assert.Equal(1, kept);
    }

    [Fact]
    public async Task A_cancel_of_a_task_that_has_not_started_is_kept_as_not_running()
    {
        var control = new BatchControl();
        var seen = new List<bool>();
        control.Keep((_, running) =>
        {
            seen.Add(running);
            return Task.CompletedTask;
        });

        Assert.True(await control.CancelTaskAsync("t2", _ => true));
        Assert.False(await control.CancelTaskAsync("t9", _ => false));

        Assert.Equal([false], seen);
    }

    [Fact]
    public async Task A_cancel_still_reaches_the_session_when_the_journal_fails()
    {
        var control = new BatchControl();
        using var cts = new CancellationTokenSource();
        control.Started("t1", cts);
        control.Keep((_, _) => throw new IOException("disk"));

        await Assert.ThrowsAsync<IOException>(() => control.CancelTaskAsync("t1", _ => true));

        Assert.True(cts.IsCancellationRequested);
    }
}
