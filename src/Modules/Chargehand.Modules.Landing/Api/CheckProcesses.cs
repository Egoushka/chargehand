using System.Diagnostics;
using System.Globalization;

namespace Chargehand.Modules.Landing.Api;

/// <summary>Every process a check started, read from /proc: its session, all descendants, and any that carries the check's mark in its environment (one that
/// detached with <c>setsid</c> has neither). A wrapper that gives its command a group of its own (a shell with <c>set -m</c>) hid the command from a kill
/// and a CPU reading by group: cancelled checks ran on for an hour, holding their cores (2026-12-24). Out of reach: a process that detached and also
/// dropped its environment, and one that keeps replacing itself with a new process and ending (only a cgroup kill would catch it).</summary>
internal static class CheckProcesses
{
    private const int KillPasses = 50;

    private const int QuietPasses = 3;

    private const string MarkName = "LAND_CHECK_RUN";

    private readonly record struct Row(int Pid, int Parent, int Session, long Cpu);

    /// <summary>Marks the environment the check starts with. A check started inside another check keeps the outer mark too, so ending the outer one ends both.</summary>
    internal static string Mark(IDictionary<string, string?> env)
    {
        var mark = Guid.NewGuid().ToString("N");
        env[MarkName] = env.TryGetValue(MarkName, out var outer) && !string.IsNullOrEmpty(outer) ? outer + ":" + mark : mark;
        return mark;
    }

    /// <summary>CPU ticks (user + system) of the check's live processes; any change is life. Zero when /proc cannot be read.</summary>
    internal static long Cpu(int root, string mark) => Of(root, mark).Sum(r => r.Cpu);

    /// <summary>Kills all of them, and looks again until several looks in a row find none: one may have started another between the look and the kill, and one
    /// that starts its successor and ends can fall between the listing of /proc and the read.</summary>
    internal static void Kill(int root, string mark)
    {
        for (int pass = 0, quiet = 0; pass < KillPasses && quiet < QuietPasses; pass++)
        {
            var live = Of(root, mark);
            quiet = live.Count == 0 ? quiet + 1 : 0;
            if (quiet > 0)
            {
                Thread.Sleep(quiet);
                continue;
            }
            var start = new ProcessStartInfo("kill") { ArgumentList = { "-KILL", "--" }, RedirectStandardError = true };
            foreach (var row in live)
                start.ArgumentList.Add(row.Pid.ToString(CultureInfo.InvariantCulture));
            using var kill = Process.Start(start);
            kill?.WaitForExit();
            Thread.Sleep(pass);   // a process in a system call dies when the call returns: look again soon, then less often
        }
    }

    private static List<Row> Of(int root, string mark)
    {
        var rows = Read();
        var parents = rows.ToDictionary(r => r.Pid, r => r.Parent);
        return [.. rows.Where(r => r.Session == root || Descends(r.Pid, root, parents) || Carries(r.Pid, mark))];
    }

    private static bool Carries(int pid, string mark)
    {
        var own = Environ($"/proc/{pid}");
        if (own.Length > 0)
            return Marked(own, mark);
        try
        {
            return Directory.GetDirectories($"/proc/{pid}/task").Any(t => Marked(Environ(t), mark));   // its main thread has ended: the threads that go on still have it
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;   // gone
        }
    }

    private static bool Marked(string environ, string mark) =>
        environ.Split('\0').Any(v => v.StartsWith(MarkName + "=", StringComparison.Ordinal) && v.Contains(mark, StringComparison.Ordinal));

    private static string Environ(string dir)
    {
        try
        {
            return File.ReadAllText(Path.Combine(dir, "environ"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";   // gone, ended, or another user's
        }
    }

    private static bool Descends(int pid, int root, Dictionary<int, int> parents)
    {
        for (var hops = 0; hops <= parents.Count; hops++)
        {
            if (pid == root)
                return true;
            if (!parents.TryGetValue(pid, out pid))
                return false;
        }
        return false;
    }

    private static List<Row> Read()
    {
        var rows = new List<Row>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
                if (int.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && Parse(pid, dir) is { } row)
                    rows.Add(row);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        return rows;
    }

    private static Row? Parse(int pid, string dir)
    {
        try
        {
            var stat = File.ReadAllText(Path.Combine(dir, "stat"));
            var f = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');   // state ppid pgrp session tty tpgid flags minflt cminflt majflt cmajflt utime stime
            var dead = f[0] is "X" || (f[0] is "Z" && Directory.GetDirectories(Path.Combine(dir, "task")).Length <= 1);   // a main thread may end before the others
            return f.Length <= 12 || dead ? null : new Row(pid, Int(f[1]), Int(f[3]), Int64(f[11]) + Int64(f[12]));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentOutOfRangeException)
        {
            return null;   // gone between the listing and the read
        }
    }

    private static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);

    private static long Int64(string s) => long.Parse(s, CultureInfo.InvariantCulture);
}
