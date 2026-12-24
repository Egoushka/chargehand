using System.Diagnostics;
using System.Globalization;

namespace Chargehand.Modules.Landing.Api;

/// <summary>Every process a check started, read from /proc: its session and all descendants, whatever process group they moved to. A wrapper that gives its
/// command a group of its own (a shell with <c>set -m</c>) hid the command from a kill and a CPU reading by group: cancelled checks ran on for an hour,
/// holding their cores (2026-12-24).</summary>
internal static class CheckProcesses
{
    private const int KillPasses = 50;

    private readonly record struct Row(int Pid, int Parent, int Session, long Cpu);

    /// <summary>CPU ticks (user + system) of the check's live processes; any change is life. Zero when /proc cannot be read.</summary>
    internal static long Cpu(int root) => Of(root).Sum(r => r.Cpu);

    /// <summary>Kills all of them, and looks again until none is left: one may have started another between the look and the kill.</summary>
    internal static void Kill(int root)
    {
        for (var pass = 0; pass < KillPasses; pass++)
        {
            var live = Of(root);
            if (live.Count == 0)
                return;
            var start = new ProcessStartInfo("kill") { ArgumentList = { "-KILL", "--" }, RedirectStandardError = true };
            foreach (var row in live)
                start.ArgumentList.Add(row.Pid.ToString(CultureInfo.InvariantCulture));
            using var kill = Process.Start(start);
            kill?.WaitForExit();
        }
    }

    private static List<Row> Of(int root)
    {
        var rows = Read();
        var parents = rows.ToDictionary(r => r.Pid, r => r.Parent);
        return [.. rows.Where(r => r.Session == root || Descends(r.Pid, root, parents))];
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
            return f.Length <= 12 || f[0] is "Z" or "X" ? null : new Row(pid, Int(f[1]), Int(f[3]), Int64(f[11]) + Int64(f[12]));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentOutOfRangeException)
        {
            return null;   // gone between the listing and the read
        }
    }

    private static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);

    private static long Int64(string s) => long.Parse(s, CultureInfo.InvariantCulture);
}
