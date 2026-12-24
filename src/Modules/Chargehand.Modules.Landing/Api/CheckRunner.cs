using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Chargehand.Modules.Landing.Api;

/// <summary>What one check run came to. <see cref="Infra"/> is set when the run could not tell pass from fail (the process was killed, a resource ran
/// out): the service retries that itself and never hands it to the agent as red.</summary>
/// <param name="Failed">The failing test ids the output names; empty when the check failed without naming any.</param>
public sealed record CheckRun(bool Passed, IReadOnlyList<string> Failed, string Tail, string? Infra, TimeSpan Elapsed);

public interface ICheckRunner
{
    /// <param name="env">LAND_REPO, LAND_BASE (service main before the landing), LAND_HEAD (the merged commit) and LAND_TREE.</param>
    Task<CheckRun> RunAsync(string dir, LandingCheck check, IReadOnlyDictionary<string, string> env, CancellationToken ct);
}

/// <summary>Runs a check command as an argument list in a checkout, never through a shell. <c>{base}</c> and <c>{head}</c> in an argument become the
/// service main before the landing and the merged commit. There is no deadline: how long a run takes is read from the run, not capped.</summary>
public sealed partial class ProcessCheckRunner : ICheckRunner
{
    private static readonly string[] InfraText = ["No space left on device", "Cannot allocate memory", "Out of memory", "Resource temporarily unavailable"];

    private const string Setsid = "/usr/bin/setsid";

    /// <summary>How long a repository's check may show no sign of life, from that repository's own record (null: no record, so no cut). Set by the host
    /// after it has built the service. A sign of life is a chunk of output or any change in the CPU time of the check's process group.</summary>
    public Func<string, TimeSpan?>? SilenceLimit { get; set; }

    /// <summary>Where the full output of a failed check is kept, one file per tree and check (null: only the tail is carried). The verdict's tail ends with the path,
    /// so a red that needs more than 40 lines can be read after the fact (2026-12-14: a 26-test failure could not be read in full).</summary>
    public string? OutputDir { get; set; }

    /// <summary>CPU ticks (user + system) of every live process in the group; any change is life. Zero when /proc cannot be read.</summary>
    internal static long GroupCpu(int group)
    {
        long sum = 0;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(dir), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
                    continue;
                string stat;
                try
                {
                    stat = File.ReadAllText(Path.Combine(dir, "stat"));
                }
                catch (IOException)
                {
                    continue;   // gone between the listing and the read
                }
                var f = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');   // state ppid pgrp session tty tpgid flags minflt cminflt majflt cmajflt utime stime
                if (f.Length > 12 && int.Parse(f[2], System.Globalization.CultureInfo.InvariantCulture) == group)
                    sum += long.Parse(f[11], System.Globalization.CultureInfo.InvariantCulture) + long.Parse(f[12], System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentOutOfRangeException)
        {
            return 0;
        }
        return sum;
    }

    private static async Task WatchAsync(int group, TimeSpan limit, Func<long> seen, CancellationTokenSource hung, CancellationToken stop)
    {
        var last = (Cpu: GroupCpu(group), Seen: seen());
        var alive = Stopwatch.StartNew();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(limit / 10, stop);
                var now = (Cpu: GroupCpu(group), Seen: seen());
                if (now != last)
                {
                    last = now;
                    alive.Restart();
                }
                else if (alive.Elapsed >= limit)
                {
                    await hung.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The check ended.
        }
    }

    /// <summary>Ends the check and everything in its group, at once and for good. A check that already ended leaves nothing to end.</summary>
    private static void EndGroup(Process p, bool grouped)
    {
        try
        {
            if (grouped)
            {
                using var kill = Process.Start(new ProcessStartInfo("kill") { ArgumentList = { "-KILL", "--", "-" + p.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) }, RedirectStandardError = true });
                kill?.WaitForExit();
            }
            p.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Gone already.
        }
    }

    public async Task<CheckRun> RunAsync(string dir, LandingCheck check, IReadOnlyDictionary<string, string> env, CancellationToken ct)
    {
        var args = Split(check.Command, env);
        var clock = Stopwatch.StartNew();
        if (args.Count == 0)
            return new CheckRun(false, [], "empty command", null, clock.Elapsed);
        // Its own session and process group (setsid execs in place when it is not a group leader, so the pid is the group id): ending the check ends
        // everything it started, and nothing it left behind keeps the pipes or the service's lock (chargehand#1274, a check hung 50 minutes).
        var grouped = OperatingSystem.IsLinux() && File.Exists(Setsid);
        var psi = new ProcessStartInfo(grouped ? Setsid : args[0]) { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        if (grouped)
            psi.ArgumentList.Add(args[0]);
        foreach (var a in args.Skip(1))
            psi.ArgumentList.Add(a);
        foreach (var (k, v) in env)
            psi.Environment[k] = v;
        try
        {
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("no process");
            p.StandardInput.Close();
            using var reading = new CancellationTokenSource();
            StringBuilder stdout = new(), stderr = new();
            long seen = 0;
            var readers = Task.WhenAll(PumpAsync(p.StandardOutput, stdout, () => Interlocked.Increment(ref seen), reading.Token),
                PumpAsync(p.StandardError, stderr, () => Interlocked.Increment(ref seen), reading.Token));
            var limit = SilenceLimit?.Invoke(env.GetValueOrDefault("LAND_REPO", ""));
            using var hung = new CancellationTokenSource();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, hung.Token);
            var watch = grouped && limit is { } w && w > TimeSpan.Zero ? WatchAsync(p.Id, w, () => Interlocked.Read(ref seen), hung, linked.Token) : Task.CompletedTask;
            try
            {
                await p.WaitForExitAsync(linked.Token);
            }
            catch (OperationCanceledException) when (hung.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                EndGroup(p, grouped);
                await reading.CancelAsync();
                string said;
                lock (stdout)
                    lock (stderr)
                        said = stdout + "\n" + stderr;
                return Kept(env, check, said, new CheckRun(false, [], Tail(said) + $"\ncheck-hung: no output and no CPU from the check's process group for {limit!.Value.TotalSeconds:0}s, the longest this repository's landings have taken; it was killed", null, clock.Elapsed));
            }
            catch (OperationCanceledException)
            {
                EndGroup(p, grouped);
                await reading.CancelAsync();
                throw;
            }
            finally
            {
                await linked.CancelAsync();   // stops the watch
                await watch;
            }
            // The check has exited, so what it wrote is already in the pipes. A child it left behind (a build server, a gradle daemon) holds the
            // pipes open and the end of the stream never comes: read on only while chunks still arrive, then stop reading. Not a deadline on the check.
            for (var before = -1L; !readers.IsCompleted && before != Interlocked.Read(ref seen);)
            {
                before = Interlocked.Read(ref seen);
                await Task.WhenAny(readers, Task.Delay(DrainSlack, CancellationToken.None));
            }
            await reading.CancelAsync();
            // A read that does not honour the cancel must not hold the verdict: what was read by now stands.
            await Task.WhenAny(readers, Task.Delay(DrainSlack, CancellationToken.None));
            string text;
            lock (stdout)
                lock (stderr)
                    text = stdout + "\n" + stderr;
            return Kept(env, check, text, Judge(p.ExitCode, text, clock.Elapsed));
        }
        catch (Win32Exception e)
        {
            return new CheckRun(false, [], e.Message, "start: " + e.Message, clock.Elapsed);
        }
    }

    /// <summary>Scheduler slack for a reader to pick up bytes that are already in a pipe whose writer has exited; the wait repeats while bytes arrive.</summary>
    private static readonly TimeSpan DrainSlack = TimeSpan.FromMilliseconds(200);

    private static async Task PumpAsync(StreamReader from, StringBuilder into, Action progressed, CancellationToken stop)
    {
        var buffer = new char[4096];
        try
        {
            for (int n; (n = await from.ReadAsync(buffer.AsMemory(), stop)) > 0;)
            {
                lock (into)
                    into.Append(buffer, 0, n);
                progressed();
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or IOException)
        {
            // The check is over and a leftover child still holds the pipe (or the process was disposed under a read that did not stop): what was read stands.
        }
    }

    /// <summary>A failed check's whole output goes to a file named by its tree and check, and the verdict's tail ends with that path. Passing checks keep nothing.
    /// A write that fails leaves the verdict as it was: keeping output must never turn a verdict into an error.</summary>
    private CheckRun Kept(IReadOnlyDictionary<string, string> env, LandingCheck check, string text, CheckRun run)
    {
        if (run.Passed || OutputDir is null)
            return run;
        try
        {
            Directory.CreateDirectory(OutputDir);
            var tree = env.GetValueOrDefault("LAND_TREE", "") is { Length: > 0 } t ? t[..Math.Min(12, t.Length)] : "no-tree";
            var safe = new string(check.Id.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray());
            var path = Path.Combine(OutputDir, $"{tree}-{safe}.log");
            File.WriteAllText(path, text);
            return run with { Tail = run.Tail + "\nfull output: " + path };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return run;
        }
    }

    internal static CheckRun Judge(int exit, string text, TimeSpan elapsed)
    {
        var tail = Tail(text);
        if (exit == 0)
            return new CheckRun(true, [], tail, null, elapsed);
        var failed = FailedIds(text);
        var infra = InfraOf(exit, text, failed.Count > 0);
        return new CheckRun(false, infra is null ? failed : [], tail, infra, elapsed);
    }

    /// <summary>A resource phrase in the output means infra only when the run named no failed test: a run that says which tests failed gave a verdict, and
    /// the phrase may be a test's own made-up error (wheelhouse prints "ENOSPC: no space left on device" from a passing test; 2026-12-14 a red suite was
    /// retried three times as "resource" and its output dropped).</summary>
    private static string? InfraOf(int exit, string text, bool namedFailures)
    {
        if (exit is 137 or 139 or 143 or 134 or < 0)
            return $"killed ({exit})";
        if (namedFailures)
            return null;
        var hit = InfraText.FirstOrDefault(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));
        return hit is null ? null : "resource: " + hit;
    }

    /// <summary>The last lines of the output: enough to see why, small enough to carry in a verdict.</summary>
    internal static string Tail(string text)
    {
        var lines = text.Split('\n');
        return string.Join('\n', lines.Skip(Math.Max(0, lines.Length - 40))).Trim();
    }

    /// <summary>Failing test ids from the formats the owner's repos print: pytest, dotnet test, cargo test, node:test / TAP.</summary>
    internal static IReadOnlyList<string> FailedIds(string text)
    {
        var ids = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var rx in new[] { Pytest(), Dotnet(), Cargo(), CargoQuiet(), Tap(), NodeSpec() })
            foreach (Match m in rx.Matches(text))
                ids.Add(m.Groups[1].Value.Trim());
        return [.. ids];
    }

    internal static List<string> Split(string command, IReadOnlyDictionary<string, string> env)
    {
        var args = new List<string>();
        var cur = new StringBuilder();
        char quote = '\0';
        var started = false;
        foreach (var c in command)
        {
            if (quote != '\0')
            {
                if (c == quote) quote = '\0'; else cur.Append(c);
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                started = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (started || cur.Length > 0) args.Add(cur.ToString());
                (cur, started) = (new StringBuilder(), false);
            }
            else
            {
                cur.Append(c);
            }
        }
        if (started || cur.Length > 0)
            args.Add(cur.ToString());
        return [.. args.Select(a => a.Replace("{base}", env.GetValueOrDefault("LAND_BASE", ""), StringComparison.Ordinal).Replace("{head}", env.GetValueOrDefault("LAND_HEAD", ""), StringComparison.Ordinal))];
    }

    [GeneratedRegex(@"^FAILED (\S+)", RegexOptions.Multiline)]
    private static partial Regex Pytest();

    [GeneratedRegex(@"^\s*Failed (\S+) \[", RegexOptions.Multiline)]
    private static partial Regex Dotnet();

    [GeneratedRegex(@"^test (\S+) \.\.\. FAILED", RegexOptions.Multiline)]
    private static partial Regex Cargo();

    /// <summary>The heading over a failed test's output, the only per-test line <c>cargo test --quiet</c> prints.</summary>
    [GeneratedRegex(@"^---- (\S+) stdout ----", RegexOptions.Multiline)]
    private static partial Regex CargoQuiet();

    [GeneratedRegex(@"^\s*not ok \d+ - (.+)$", RegexOptions.Multiline)]
    private static partial Regex Tap();

    // node --test's spec reporter: a failed test or file is a line that starts with the cross, its time in brackets at the end
    [GeneratedRegex(@"^\s*\u2716 (.+?)(?: \(\d[\d.]*ms\))?\s*$", RegexOptions.Multiline)]
    private static partial Regex NodeSpec();
}
