using Chargehand.Kernel;

namespace Chargehand.Tests;

/// <summary>A load governor whose box is always quiet, so a test's parallelism does not depend on the load of the machine that runs it.</summary>
internal static class QuietLoad
{
    public static ILoadGovernor Governor() =>
        new LoadGovernor([new DelegateLoadProbe("load", _ => ValueTask.FromResult<LoadReading?>(new LoadReading(0, 1024, 1)))]);
}
