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

    /// <summary>A named pipe the check writes to when it got that far; reading it waits for exactly that.</summary>
    private static string Fifo(TempDir dir)
    {
        var path = Path.Combine(dir.Path, "ready");
        using var made = System.Diagnostics.Process.Start("mkfifo", [path]);
        made.WaitForExit();
        return path;
    }

    private static async Task<string> Said(string fifo) => (await Task.Run(() => File.ReadAllText(fifo)).WaitAsync(TimeSpan.FromSeconds(60))).Trim();

    private static void End(int pid)
    {
        using var kill = System.Diagnostics.Process.Start("kill", ["-KILL", pid.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        kill.WaitForExit();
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

    [Fact]
    public async Task A_check_silent_for_longer_than_its_limit_is_killed_whole_and_says_why_while_a_working_one_is_left_alone()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var dir = new TempDir();
        var pidFile = Path.Combine(dir.Path, "child.pid");
        File.WriteAllText(Path.Combine(dir.Path, "hang.sh"), $"sleep 100000 &\necho $! > '{pidFile}'\nwait\n");
        File.WriteAllText(Path.Combine(dir.Path, "busy.sh"), "i=0\nwhile [ $i -lt 40 ]; do i=$((i+1)); echo tick $i; sleep 0.1; done\n");
        var runner = new ProcessCheckRunner { SilenceLimit = _ => TimeSpan.FromSeconds(2) };
        var env = new Dictionary<string, string> { ["LAND_REPO"] = "o/r" };

        var busy = await runner.RunAsync(dir.Path, new LandingCheck("busy", "sh busy.sh"), env, CancellationToken.None);
        Assert.True(busy.Passed, "a check that keeps printing is alive for longer than the limit");

        var hung = await runner.RunAsync(dir.Path, new LandingCheck("hang", "sh hang.sh"), env, CancellationToken.None);
        Assert.False(hung.Passed);
        Assert.Contains("check-hung", hung.Tail, StringComparison.Ordinal);
        var child = int.Parse(File.ReadAllText(pidFile).Trim(), System.Globalization.CultureInfo.InvariantCulture);
        for (var i = 0; i < 100 && Alive(child); i++)
            await Task.Delay(50);
        Assert.False(Alive(child), "what the hung check started is gone");

        var unbounded = new ProcessCheckRunner();   // no record, no limit: nothing is cut
        Assert.True((await unbounded.RunAsync(dir.Path, new LandingCheck("busy", "sh busy.sh"), env, CancellationToken.None)).Passed);
    }

    [Theory]
    [InlineData("set -m\n")]       // a wrapper that runs its command in a process group of its own, as the core-lease wrapper does
    [InlineData("exec_in=setsid\n")]   // and one that gives it a session of its own
    public async Task Cancelling_a_check_kills_a_command_its_wrapper_moved_to_another_group(string wrapper)
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var dir = new TempDir();
        var ready = Fifo(dir);
        File.WriteAllText(Path.Combine(dir.Path, "child.sh"), $"echo $$ > '{ready}'\nexec sleep 100000\n");
        File.WriteAllText(Path.Combine(dir.Path, "wrap.sh"), wrapper + "$exec_in bash child.sh &\nwait\n");
        using var cancel = new CancellationTokenSource();
        var run = new ProcessCheckRunner().RunAsync(dir.Path, new LandingCheck("wrapped", "bash wrap.sh"), new Dictionary<string, string>(), cancel.Token);
        var child = int.Parse(await Said(ready), System.Globalization.CultureInfo.InvariantCulture);

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        Assert.False(Alive(child), "the wrapped command is gone when the cancel returns, so it holds no cores");
    }

    [Theory]
    [InlineData("setsid bash fork.sh &\nwait\n")]
    [InlineData("set -m\nsetsid bash fork.sh &\nwait\nsleep 100000\n")]   // setsid forks and its parent ends: nothing links the loop to the check but the mark
    public async Task Cancelling_a_check_ends_a_detached_command_that_keeps_starting_others(string wrap)
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var dir = new TempDir();
        var ready = Fifo(dir);
        var pids = Path.Combine(dir.Path, "pids");
        File.WriteAllText(Path.Combine(dir.Path, "fork.sh"), $"echo $$ >> '{pids}'; n=0\nwhile [ $n -lt 2000 ]; do sleep 100000 & echo $! >> '{pids}'; n=$((n+1)); [ $n = 10 ] && echo go > '{ready}'; sleep 0.005; done\n");
        File.WriteAllText(Path.Combine(dir.Path, "wrap.sh"), wrap);
        using var cancel = new CancellationTokenSource();
        var run = new ProcessCheckRunner().RunAsync(dir.Path, new LandingCheck("detached", "bash wrap.sh"), new Dictionary<string, string>(), cancel.Token);
        await Said(ready);

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        var started = File.ReadAllLines(pids).Select(p => int.TryParse(p, out var pid) ? pid : 0).Where(p => p > 0).ToList();
        var left = started.Where(Alive).ToList();
        left.ForEach(End);   // a red run leaves nothing behind either
        Assert.NotEmpty(started);
        Assert.Empty(left);
    }

    [Fact]
    public async Task Cancelling_a_check_ends_a_detached_process_whose_main_thread_has_ended()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var dir = new TempDir();
        var ready = Fifo(dir);
        File.WriteAllText(Path.Combine(dir.Path, "t.py"), $"import ctypes, os, threading\nmain = threading.get_native_id()\ndef work():\n    while open(f'/proc/self/task/{{main}}/stat').read().rsplit(')')[-1].split()[0] != 'Z':\n        pass\n    open('{ready}', 'w').write(f'{{os.getpid()}}\\n')\n    threading.Event().wait()\nthreading.Thread(target=work).start()\nctypes.CDLL(None).pthread_exit(None)\n");
        File.WriteAllText(Path.Combine(dir.Path, "wrap.sh"), "set -m\nsetsid python3 t.py &\nwait\nsleep 100000\n");
        using var cancel = new CancellationTokenSource();
        var run = new ProcessCheckRunner().RunAsync(dir.Path, new LandingCheck("headless", "bash wrap.sh"), new Dictionary<string, string>(), cancel.Token);
        var pid = int.Parse(await Said(ready), System.Globalization.CultureInfo.InvariantCulture);

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        var left = Directory.Exists($"/proc/{pid}/task") && Directory.GetDirectories($"/proc/{pid}/task").Length > 1;
        if (left)
            End(pid);
        Assert.False(left, "the thread that went on is gone too");
    }

    [Fact]
    public async Task A_silent_check_that_computes_in_another_process_group_is_alive()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "wrap.sh"), "set -m\nbash -c 'end=$((SECONDS + 4)); while [ $SECONDS -lt $end ]; do :; done' &\nwait\n");
        var runner = new ProcessCheckRunner { SilenceLimit = _ => TimeSpan.FromSeconds(2) };

        var run = await runner.RunAsync(dir.Path, new LandingCheck("quiet", "bash wrap.sh"), new Dictionary<string, string> { ["LAND_REPO"] = "o/r" }, CancellationToken.None);

        Assert.True(run.Passed, run.Tail);
    }
}
