namespace AgentClientProtocol;

internal static class TaskGrace
{
    /// <summary>Waits for <paramref name="task"/> for at most <paramref name="grace"/>; neither its fault nor the timeout throws. The timer is cancelled when the task wins.</summary>
    public static async Task WaitUpToAsync(Task task, TimeSpan grace)
    {
        using var timer = new CancellationTokenSource();
        await Task.WhenAny(task, Task.Delay(grace, timer.Token)).ConfigureAwait(false);
        await timer.CancelAsync().ConfigureAwait(false);
    }
}
