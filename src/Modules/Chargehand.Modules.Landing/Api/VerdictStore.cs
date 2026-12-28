using Chargehand.Modules.Landing.Engine;

namespace Chargehand.Modules.Landing.Api;

/// <summary>What a check came to on one tree. <paramref name="TestsRan"/> is whether it had at least one test to answer for; null when nothing says.
/// <paramref name="Base"/> is main's commit the check picked its tests against: a pass covers the changes since it and no older ones. Null when not known.</summary>
public sealed record StoredVerdict(bool Passed, IReadOnlyList<string> Failed, bool? TestsRan = null, string? Base = null)
{
    /// <summary>True when the service measured it itself; false when a caller recorded it. Required checks ignore caller-recorded verdicts.</summary>
    internal bool Measured { get; init; } = true;
}

/// <summary>Check results keyed by the content they ran on: repository, tree hash, check id and command (ADR 0102, lesson 1 of 2026-12-13). The service
/// never runs a check on a tree it already has a measured verdict for (required checks ignore a verdict a caller recorded); a caller that tested the same
/// tree before (<c>ws test</c>) records it here too. Infra errors are never stored, nor is a failure that named no test: it may be the box's own (a compiler
/// that is missing), and would outlive the repair. Kept in memory and in an append-only file, so a restart keeps it.</summary>
public sealed class VerdictStore
{
    private readonly JsonLines _file;
    private readonly Dictionary<string, StoredVerdict> _byKey = [];
    private readonly object _lock = new();

    public VerdictStore(string path)
    {
        _file = new JsonLines(path);
        foreach (var row in _file.ReadAll())
        {
            if (ReadRow(row) is not { } read)
                continue;
            if (_byKey.TryGetValue(read.Key, out var seen) && seen.Measured && !read.Measured)
                continue;
            _byKey[read.Key] = read.Verdict;
        }
    }

    private static (string Key, StoredVerdict Verdict, bool Measured)? ReadRow(Dictionary<string, string[]> row)
    {
        if (!row.TryGetValue("key", out var k) || k.Length == 0 || !row.TryGetValue("passed", out var p) || p.Length == 0)
            return null;
        var measured = Flag(row, "measured", false);
        var verdict = new StoredVerdict(p[0] == "true", row.GetValueOrDefault("failed") ?? [], OptionalFlag(row, "tests_ran"),
            row.TryGetValue("base", out var b) ? b[0] : null)
        { Measured = measured };
        return (k[0], verdict, measured);
    }

    private static bool Flag(Dictionary<string, string[]> row, string key, bool fallback) => OptionalFlag(row, key) ?? fallback;

    private static bool? OptionalFlag(Dictionary<string, string[]> row, string key) =>
        row.TryGetValue(key, out var v) && v.Length > 0 && bool.TryParse(v[0], out var value) ? value : null;

    public static string Key(string repo, string tree, LandingCheck check) => $"{repo}\u001f{tree}\u001f{check.Id}\u001f{check.Command}";

    public StoredVerdict? Get(string repo, string tree, LandingCheck check) => Get(repo, tree, check, measuredOnly: false);

    internal StoredVerdict? Get(string repo, string tree, LandingCheck check, bool measuredOnly)
    {
        lock (_lock)
            return _byKey.GetValueOrDefault(Key(repo, tree, check)) is { } seen && (!measuredOnly || seen.Measured) && (seen.Passed || seen.Failed.Count > 0) ? seen : null;   // older files hold unnamed failures
    }

    public void Record(string repo, string tree, LandingCheck check, bool passed, IReadOnlyList<string> failed, bool? testsRan = null, string? against = null) =>
        Store(repo, tree, check, passed, failed, testsRan, against, measured: true);

    /// <summary>Stores a verdict a caller reported through the socket. Required checks ignore it, and a measured verdict is never replaced by one.</summary>
    internal void RecordCaller(string repo, string tree, LandingCheck check, bool passed, IReadOnlyList<string> failed, bool? testsRan = null, string? against = null) =>
        Store(repo, tree, check, passed, failed, testsRan, against, measured: false);

    private void Store(string repo, string tree, LandingCheck check, bool passed, IReadOnlyList<string> failed, bool? testsRan, string? against, bool measured)
    {
        if (!passed && failed.Count == 0)
            return;
        var key = Key(repo, tree, check);
        lock (_lock)
        {
            if (_byKey.TryGetValue(key, out var seen))
            {
                if (!measured && seen.Measured)
                    return;
                if (seen.Measured == measured && seen.Passed == passed && (testsRan is null || seen.TestsRan == testsRan))
                    return;
            }
            _byKey[key] = new StoredVerdict(passed, failed, testsRan, against) { Measured = measured };
            var row = new Dictionary<string, string[]> { ["key"] = [key], ["passed"] = [passed ? "true" : "false"], ["failed"] = [.. failed], ["measured"] = [measured ? "true" : "false"] };
            if (testsRan is { } known)
                row["tests_ran"] = [known ? "true" : "false"];
            if (against is not null)
                row["base"] = [against];
            _file.Append(row);
        }
    }
}
