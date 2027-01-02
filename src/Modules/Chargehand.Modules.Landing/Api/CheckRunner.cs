using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Chargehand.Modules.Landing.Api;

/// <summary>What one check run came to. <see cref="Infra"/> is set when the run could not tell pass from fail (the process was killed, a resource ran
/// out): the service retries that itself and never hands it to the agent as red.</summary>
/// <param name="Failed">The failing test ids the output names; empty when the check failed without naming any.</param>
public sealed record CheckRun(bool Passed, IReadOnlyList<string> Failed, string Tail, string? Infra, TimeSpan Elapsed)
{
    /// <summary>What the whole output says about the run's own work; the tail does not always reach it.</summary>
    internal CheckOutput Output { get; init; } = CheckOutput.Unknown;

    internal DateTimeOffset? Began { get; init; }
}

public interface ICheckRunner
{
    /// <param name="env">LAND_REPO, LAND_BASE (service main before the landing), LAND_HEAD (the merged commit) and LAND_TREE. On a rerun on main also LAND_FAILED: the names that
    /// failed with the change, one per line. They come from the change's own output, so a script must treat them as data. A command that runs only those prints
    /// a line that starts with "only LAND_FAILED ran: "; one that cannot tell what a name means runs everything.</param>
    Task<CheckRun> RunAsync(string dir, LandingCheck check, IReadOnlyDictionary<string, string> env, CancellationToken ct);
}

/// <summary>Runs a check command as an argument list in a checkout, never through a shell. <c>{base}</c> and <c>{head}</c> in an argument become the
/// service main before the landing and the merged commit. There is no deadline: how long a run takes is read from the run, not capped.</summary>
public sealed partial class ProcessCheckRunner : ICheckRunner
{
    private static readonly string[] InfraText = ["No space left on device", "Cannot allocate memory", "Out of memory", "Resource temporarily unavailable"];

    private const string Setsid = "/usr/bin/setsid";

    /// <summary>How long a repository's check may show no sign of life, from that repository's own record (null: no record, so no cut). Set by the host
    /// after it has built the service. A sign of life is a chunk of output or any change in the CPU time of the processes it started.</summary>
    public Func<string, TimeSpan?>? SilenceLimit { get; set; }

    /// <summary>Where the full output of a failed check is kept, one file per tree and check (null: only the tail is carried). The verdict's tail ends with the path,
    /// so a red that needs more than 40 lines can be read after the fact (2026-12-14: a 26-test failure could not be read in full).</summary>
    public string? OutputDir { get; set; }

    private static async Task WatchAsync(int root, string mark, TimeSpan limit, Func<long> seen, CancellationTokenSource hung, CancellationToken stop)
    {
        var last = (Cpu: CheckProcesses.Cpu(root, mark), Seen: seen());
        var alive = Stopwatch.StartNew();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(limit / 10, stop);
                var now = (Cpu: CheckProcesses.Cpu(root, mark), Seen: seen());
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

    /// <summary>Ends the check and everything it started, at once and for good. A check that already ended leaves nothing to end.</summary>
    private static void EndGroup(Process p, string mark, bool grouped)
    {
        try
        {
            if (grouped)
                CheckProcesses.Kill(p.Id, mark);
            p.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Gone already.
        }
    }

    /// <summary>The check's process: its command, and this service's environment with the landing's own variables in place of any inherited ones.</summary>
    private static ProcessStartInfo StartInfo(string dir, List<string> args, bool grouped, IReadOnlyDictionary<string, string> env)
    {
        var psi = new ProcessStartInfo(grouped ? Setsid : args[0]) { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        if (grouped)
            psi.ArgumentList.Add(args[0]);
        foreach (var a in args.Skip(1))
            psi.ArgumentList.Add(a);
        foreach (var told in (string[])["LAND_STOP_EARLY", "LAND_FAILED"])   // a service that runs inside a landing check (this repo's own tests) has the outer one's
            psi.Environment.Remove(told);
        foreach (var (k, v) in env)
            psi.Environment[k] = v;
        return psi;
    }

    public async Task<CheckRun> RunAsync(string dir, LandingCheck check, IReadOnlyDictionary<string, string> env, CancellationToken ct)
    {
        var args = Split(check.Command, env);
        var clock = Stopwatch.StartNew();
        if (args.Count == 0)
            return new CheckRun(false, [], "empty command", null, clock.Elapsed);
        args = [.. check.Under, .. args];
        // Its own session (setsid execs in place when it is not a group leader, so the pid is the session id): ending the check ends
        // everything it started, and nothing it left behind keeps the pipes or the service's lock (chargehand#1274, a check hung 50 minutes).
        var grouped = OperatingSystem.IsLinux() && File.Exists(Setsid);
        var psi = StartInfo(dir, args, grouped, env);
        var mark = CheckProcesses.Mark(psi.Environment);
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
            var watch = grouped && limit is { } w && w > TimeSpan.Zero ? WatchAsync(p.Id, mark, w, () => Interlocked.Read(ref seen), hung, linked.Token) : Task.CompletedTask;
            try
            {
                await p.WaitForExitAsync(linked.Token);
            }
            catch (OperationCanceledException) when (hung.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                EndGroup(p, mark, grouped);
                await reading.CancelAsync();
                string said;
                lock (stdout)
                    lock (stderr)
                        said = stdout + "\n" + stderr;
                return Kept(env, check, said, new CheckRun(false, [], Tail(said) + $"\ncheck-hung: no output and no CPU from the check's processes for {limit!.Value.TotalSeconds:0}s, longer than this repository's landings normally take from submit to verdict; it was killed", null, clock.Elapsed));
            }
            catch (OperationCanceledException)
            {
                EndGroup(p, mark, grouped);
                await reading.CancelAsync();
                throw;
            }
            finally
            {
                await linked.CancelAsync();   // stops the watch
                await watch;
            }
            if (check.Under.Count > 0)
                EndGroup(p, mark, grouped);   // nothing it left behind may write its records once they are read
            // The check has exited, so what it wrote is already in the pipes. A child it left behind (a build server, a gradle daemon) holds the
            // pipes open and the end of the stream never comes: read while chunks arrive, at most DrainLimit, so a talking child cannot hold the verdict. Not a deadline on the check.
            var exitedAt = clock.Elapsed;
            for (var before = -1L; !readers.IsCompleted && before != Interlocked.Read(ref seen) && clock.Elapsed - exitedAt < DrainLimit;)
            {
                before = Interlocked.Read(ref seen);
                await Task.WhenAny(readers, Task.Delay(DrainSlack, CancellationToken.None));
            }
            await reading.CancelAsync();
            // A read that does not honour the cancel must not hold the verdict: what was read by now stands.
            await Task.WhenAny(readers, Task.Delay(DrainSlack, CancellationToken.None));
            string text;
            int own;
            lock (stdout)
                lock (stderr)
                    (text, own) = (stdout + "\n" + stderr, stdout.Length);
            return Kept(env, check, text, CheckConfine.Judged(check, p.ExitCode, text, Judge(p.ExitCode, text, clock.Elapsed, own)) with { Output = CheckOutput.Read(text) with { Build = psi.Environment.TryGetValue("WHEELHOUSE_BUILD", out var build) ? build : null } });
        }
        catch (Win32Exception e)
        {
            return new CheckRun(false, [], e.Message, "start: " + e.Message, clock.Elapsed);
        }
    }

    /// <summary>Scheduler slack for a reader to pick up bytes that are already in a pipe whose writer has exited; the wait repeats while bytes arrive, at most DrainLimit (a child left behind cannot hold the verdict).</summary>
    private static readonly TimeSpan DrainSlack = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan DrainLimit = TimeSpan.FromSeconds(2);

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

    internal static CheckRun Judge(int exit, string text, TimeSpan elapsed, int? stdout = null)
    {
        var tail = Tail(text);
        if (exit == 0)
            return new CheckRun(true, [], tail, null, elapsed);
        var failed = FailedIds(text, stdout);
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

    /// <summary>Failing test ids from the formats the owner's repos print: pytest, unittest, dotnet test, cargo test, node:test / TAP, and the files <c>ws test</c>
    /// and a repo's own <c>tests/run.sh</c> name. Only a test's own name counts: "(failures=1)" was one until 2026-12-25, so a change that broke one test was let
    /// through on any main where one other test was red.</summary>
    /// <param name="stdout">How much of the text is standard output (null: all of it). The runner's own summary is only looked for there.</param>
    internal static IReadOnlyList<string> FailedIds(string text, int? stdout = null)
    {
        var ids = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var rx in new[] { Pytest(), Dotnet(), Cargo(), CargoQuiet(), Tap(), NodeSpec(), Unittest(), WsTestFile(), ScriptFile() })
            foreach (Match m in rx.Matches(text))
                ids.Add(m.Groups[1].Value.Trim());
        // only when the runner counts more failures than files: a failed script may print such lines of its own
        if (ScriptSummary().Matches(text[..(stdout ?? text.Length)]).LastOrDefault() is { } sum && int.Parse(sum.Groups[1].Value, CultureInfo.InvariantCulture) > ScriptFile().Matches(text).Select(m => m.Groups[1].Value).Distinct().Count())
            ids.UnionWith(ScriptFindings(text, sum));
        return [.. ids];
    }

    /// <summary>Starts the name of a failed check that is no test (<c>FAIL shellcheck</c>). Such a check reads many files, so its name alone does not say whose
    /// failure it is: the id carries one finding of it after <see cref="Finding"/>, or none when its output shows none.</summary>
    internal const string NoTest = "check ";
    internal const string Finding = " | ";
    private const int MostFindings = 200;

    /// <summary>One id per line a failed check printed above its FAIL line. Numbers that stand alone are left out, so a finding that only moved is the same
    /// one, and a line printed twice is two ids, so one more of the same is a new one. What follows the runner's summary (stderr, which carries no FAIL line)
    /// may belong to any failed check, so it counts as a finding of each: homelab's policy check reports a stale render there only. A
    /// logger's own line below error level is no finding, and every digit is left out there: such lines carry a time, which no two runs share.</summary>
    private static List<string> ScriptFindings(string text, Match end)
    {
        List<string> ids = [], said = [], names = [];
        IEnumerable<string> Each(string name, List<string> lines) =>
            lines.GroupBy(l => l, StringComparer.Ordinal).SelectMany(g => g.Select((l, n) => name + Finding + l + (n == 0 ? "" : $" ({n + 1})")));
        foreach (var line in text[..end.Index].Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            if (!ScriptLine().IsMatch(line))
            {
                said.Add(Number().Replace(line, "#"));
                continue;
            }
            if (ScriptCheck().Match(line) is { Success: true } m)
            {
                var name = NoTest + m.Groups[1].Value;
                names.Add(name);
                ids.AddRange(said.Count is 0 or > MostFindings ? [name] : Each(name, said));
            }
            said.Clear();
        }
        var after = text[(end.Index + end.Length)..].Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !SlotLine().IsMatch(l) && !QuietLog().IsMatch(l))
            .Select(l => "after the summary: " + Digits().Replace(l, "#")).ToList();
        foreach (var name in names.Distinct(StringComparer.Ordinal))
            ids.AddRange(after.Count > MostFindings ? [name] : Each(name, after));
        return ids;
    }

    /// <summary>The ids as a person reads them: a check once, whatever it found.</summary>
    internal static List<string> Names(IEnumerable<string> ids) =>
        [.. ids.Select(f => f.StartsWith(NoTest, StringComparison.Ordinal) ? f.Split(Finding)[0] : f).Distinct(StringComparer.Ordinal)];

    /// <summary>Why the checks that are no test count against the change, for the verdict; empty when there is none.</summary>
    internal static string WhyCounted(IEnumerable<string> ids) =>
        string.Concat(ids.Where(f => f.StartsWith(NoTest, StringComparison.Ordinal)).GroupBy(f => f.Split(Finding)[0], StringComparer.Ordinal).Select(g =>
            g.First().Contains(Finding, StringComparison.Ordinal)
                ? $"; {g.Key}: {g.Count()} line(s) that main does not have, one is: {g.First()[(g.Key.Length + Finding.Length)..]}"
                : $"; {g.Key}: its output shows no finding, so nobody can tell whether main has it too"));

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

    [GeneratedRegex(@"^FAILED ([^\s(]\S*)", RegexOptions.Multiline)]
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
    [GeneratedRegex(@"^\s*\u2716 (?!failing tests:)(.+?)(?: \(\d[\d.]*ms\))?\s*$", RegexOptions.Multiline)]
    private static partial Regex NodeSpec();

    [GeneratedRegex(@"^(?:FAIL|ERROR): \S+ \(([\w.]+)\)", RegexOptions.Multiline)]
    private static partial Regex Unittest();

    // the heading over each file whose failure stood when it was run again alone
    [GeneratedRegex(@"^=== (\S+\.\w+)(?: \[.*\])?\r?$", RegexOptions.Multiline)]
    private static partial Regex WsTestFile();

    [GeneratedRegex(@"^FAIL +(\S+/\S+\.(?:sh|py|mjs))\b", RegexOptions.Multiline)]
    private static partial Regex ScriptFile();

    // the last line of a repo's tests/run.sh, whose `FAIL <name>` lines are then its own and not a test's output
    [GeneratedRegex(@"^\d+ passed, (\d{1,6}) failed, \d+ skipped\r?$", RegexOptions.Multiline)]
    private static partial Regex ScriptSummary();

    [GeneratedRegex(@"^FAIL +(?!\S+/\S+\.(?:sh|py|mjs)\b)([A-Za-z].*?)(?:  \(.*\))?$")]
    private static partial Regex ScriptCheck();

    [GeneratedRegex(@"^(?:PASS|FAIL|SKIP|WIDEN|STOP) +\S")]
    private static partial Regex ScriptLine();

    // heavy-slot's own words on stderr while a check waits for room: how often it says them differs from run to run
    [GeneratedRegex(@"^(?:load-gate|heavy-slot|admission): ")]
    private static partial Regex SlotLine();

    [GeneratedRegex(@"\b\d+\b")]
    private static partial Regex Number();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    // logfmt, as yq writes it; a line whose level is error stays a finding
    [GeneratedRegex(@"^(?:time=\S+ )?level=(?:WARN|INFO|DEBUG) ", RegexOptions.IgnoreCase)]
    private static partial Regex QuietLog();
}
