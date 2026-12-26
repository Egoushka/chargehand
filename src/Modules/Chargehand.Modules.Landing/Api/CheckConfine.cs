namespace Chargehand.Modules.Landing.Api;

/// <summary>Runs a check command that can write only where it is told to: <c>--rw PATH ... -- command args</c>. Reading and running stay open. The check
/// runs the branch's own code as the service's user, so without this it can write the records a later landing skips work on, and the service's repositories.
/// Anything that goes wrong ends the run with a failure; nothing falls back to running unconfined.</summary>
public static class CheckConfine
{
    /// <summary>The exit code of a run that could not be confined.</summary>
    public const int Refused = 70;

    /// <summary>The first Landlock version that can also scope signals and abstract sockets to the confined processes.</summary>
    private const long MinimumAbi = 6;

    // Every right that changes a file or a directory: write, remove dir, remove file, make char/dir/reg/sock/fifo/block/sym, refer, truncate, device ioctl.
    // Execute (bit 0), read file (bit 2) and read dir (bit 3) are not handled, so they stay as they were.
    private const ulong Writes = (1UL << 1) | (1UL << 4) | (1UL << 5) | (1UL << 6) | (1UL << 7) | (1UL << 8) | (1UL << 9) | (1UL << 10) | (1UL << 11)
        | (1UL << 12) | (1UL << 13) | (1UL << 14) | (1UL << 15);

    private const ulong FileWrites = (1UL << 1) | (1UL << 14) | (1UL << 15);   // the rights a rule on a single file may name
    private const ulong AbstractSockets = 1, Signals = 2;

    public static int Run(IReadOnlyList<string> args)
    {
        var writable = new List<string>();
        var at = 0;
        for (; at + 1 < args.Count && args[at] == "--rw"; at += 2)
            writable.Add(args[at + 1]);
        var command = args.Skip(at + 1).ToList();
        if (at >= args.Count || args[at] != "--" || command.Count == 0)
        {
            Console.Error.WriteLine("check-confine: usage: --rw PATH ... -- command args");
            return Refused;
        }
        try
        {
            Confine(writable);
            LinuxCalls.Exec(command);
        }
        catch (Exception e) when (e is IOException or PlatformNotSupportedException or EntryPointNotFoundException or DllNotFoundException)
        {
            Console.Error.WriteLine("check-confine: " + e.Message);
        }
        return Refused;
    }

    /// <summary>A confined run that the launcher refused says nothing about the change: it is an infrastructure failure, on main as well, so it holds a
    /// landing and excuses nothing.</summary>
    internal static CheckRun Judged(LandingCheck check, int exit, string text, CheckRun run) =>
        check.Under.Count > 0 && exit == Refused && text.Contains("check-confine:", StringComparison.Ordinal)
            ? run with { Failed = [], Infra = "not confined" }
            : run;

    /// <summary>Takes the rules for the calling thread.</summary>
    internal static void Confine(IReadOnlyList<string> writable)
    {
        if (LinuxCalls.LandlockAbi() is var abi && abi < MinimumAbi)
            throw new PlatformNotSupportedException($"Landlock ABI {abi}, {MinimumAbi} needed");
        using var rules = LinuxCalls.Ruleset(new LinuxCalls.RulesetAttr { HandledAccessFs = Writes, Scoped = AbstractSockets | Signals });
        foreach (var path in writable)
        {
            using var target = LinuxCalls.OpenNoLinks(path, LinuxCalls.PathOnly);
            LinuxCalls.Allow(rules, target, LinuxCalls.IsDirectory(target) ? Writes : FileWrites);
        }
        LinuxCalls.Restrict(rules);
    }
}
