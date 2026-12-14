using System.Diagnostics;
using Chargehand.Modules.Landing.Api;
using Chargehand.Tests;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>chargehand#1274: a check that never ends must not hold a repository's line, or the service's lock, for good.</summary>
public sealed class LandingCancelTests
{
    [Fact]
    public async Task Cancelling_a_check_kills_everything_it_started_not_only_its_own_process()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var dir = new TempDir();
        var pidFile = Path.Combine(dir.Path, "child.pid");
        File.WriteAllText(Path.Combine(dir.Path, "hang.sh"), $"sleep 100000 &\necho $! > '{pidFile}'\nwait\n");
        using var cancel = new CancellationTokenSource();
        var run = new ProcessCheckRunner().RunAsync(dir.Path, new LandingCheck("hang", "sh hang.sh"), new Dictionary<string, string>(), cancel.Token);
        for (var i = 0; i < 200 && !File.Exists(pidFile); i++)
            await Task.Delay(50);
        var child = int.Parse(File.ReadAllText(pidFile).Trim(), System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(Directory.Exists($"/proc/{child}"), "the check's child is running before the cancel");

        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        for (var i = 0; i < 100 && Alive(child); i++)
            await Task.Delay(50);
        Assert.False(Alive(child), "the child the check started is gone with it");
    }

    private static bool Alive(int pid)
    {
        try
        {
            var state = File.ReadAllText($"/proc/{pid}/stat");
            return !state.Contains(") Z ", StringComparison.Ordinal);   // a zombie is dead; only its parent has not reaped it
        }
        catch (IOException)
        {
            return false;
        }
    }
}
