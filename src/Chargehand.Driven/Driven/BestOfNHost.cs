using Chargehand.Config;
using Chargehand.Kernel;
using Chargehand.Modules.Evaluation.Api;
using Chargehand.Modules.Tasks.Api;

namespace Chargehand.Driven;

/// <summary>Where the host puts best-of-N in front of a runner: the profile's <c>driven.best_of_n</c> is the only switch, and a task's own <c>best_of_n</c> flag the per-task one.</summary>
internal static class BestOfNHost
{
    /// <summary>The runner itself when <c>driven.best_of_n</c> is not set; else the best-of-N decorator over it. <paramref name="restrictedData"/> keeps every task of the batch off the free models.</summary>
    public static ITaskRunner Wrap(ITaskRunner runner, DrivenSettings settings, bool restrictedData, ILoadGovernor? governor) =>
        settings.BestOfN is { } options ? new BestOfNTaskRunner(runner, options.ToOptions(), _ => restrictedData, governor) : runner;
}
