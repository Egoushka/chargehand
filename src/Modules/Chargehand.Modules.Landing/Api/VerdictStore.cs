using Chargehand.Modules.Landing.Engine;

namespace Chargehand.Modules.Landing.Api;

/// <summary>What a check came to on one tree. <paramref name="TestsRan"/> is whether it had at least one test to answer for; null when nothing says.
/// <paramref name="Base"/> is main's commit the check picked its tests against: a pass covers the changes since it and no older ones. Null when not known.</summary>
public sealed record StoredVerdict(bool Passed, IReadOnlyList<string> Failed, bool? TestsRan = null, string? Base = null);

/// <summary>Check results keyed by the content they ran on: repository, tree hash, check id and command (ADR 0102, lesson 1 of 2026-12-13). The service
/// never runs a check on a tree it already has a verdict for; a caller that tested the same tree before (<c>ws test</c>) records it here too. Infra
/// errors are never stored, nor is a failure that named no test: it may be the box's own (a compiler that is missing), and would outlive the
/// repair. Kept in memory and in an append-only file, so a restart keeps it.</summary>
public sealed class VerdictStore
{
    private readonly JsonLines _file;
    private readonly Dictionary<string, StoredVerdict> _byKey = [];
    private readonly object _lock = new();

    public VerdictStore(string path)
    {
        _file = new JsonLines(path);
        foreach (var row in _file.ReadAll())
            if (row.TryGetValue("key", out var k) && row.TryGetValue("passed", out var p))
                _byKey[k[0]] = new StoredVerdict(p[0] == "true", row.GetValueOrDefault("failed") ?? [],
                    row.TryGetValue("tests_ran", out var t) && bool.TryParse(t[0], out var ran) ? ran : null, row.TryGetValue("base", out var b) ? b[0] : null);
    }

    public static string Key(string repo, string tree, LandingCheck check) => $"{repo}\u001f{tree}\u001f{check.Id}\u001f{check.Command}";

    public StoredVerdict? Get(string repo, string tree, LandingCheck check)
    {
        lock (_lock)
            return _byKey.GetValueOrDefault(Key(repo, tree, check)) is { } seen && (seen.Passed || seen.Failed.Count > 0) ? seen : null;   // older files hold unnamed failures
    }

    public void Record(string repo, string tree, LandingCheck check, bool passed, IReadOnlyList<string> failed, bool? testsRan = null, string? against = null)
    {
        if (!passed && failed.Count == 0)
            return;
        var key = Key(repo, tree, check);
        lock (_lock)
        {
            if (_byKey.TryGetValue(key, out var seen) && seen.Passed == passed && (testsRan is null || seen.TestsRan == testsRan))
                return;
            _byKey[key] = new StoredVerdict(passed, failed, testsRan, against);
        }
        var row = new Dictionary<string, string[]> { ["key"] = [key], ["passed"] = [passed ? "true" : "false"], ["failed"] = [.. failed] };
        if (testsRan is { } known)
            row["tests_ran"] = [known ? "true" : "false"];
        if (against is not null)
            row["base"] = [against];
        _file.Append(row);
    }
}
