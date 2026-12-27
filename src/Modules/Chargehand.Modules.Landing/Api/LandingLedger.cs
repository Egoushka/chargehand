using Chargehand.Modules.Landing.Engine;

namespace Chargehand.Modules.Landing.Api;

/// <summary>The service's record (ADR 0102, lesson 10): one line per state change, stamped by the service's clock. A landing writes any number of
/// <c>stage</c> lines and exactly one <c>verdict</c> line; only the verdict wakes anyone. A report is printed from here, never typed.</summary>
public sealed class LandingLedger(string path, TimeProvider? clock = null)
{
    private readonly JsonLines _file = new(path);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    internal DateTimeOffset Now => _clock.GetUtcNow();

    public void Append(string kind, string id, string repo, IReadOnlyDictionary<string, string[]>? fields = null)
    {
        var row = new Dictionary<string, string[]>
        {
            ["at"] = [_clock.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture)],
            ["kind"] = [kind],
            ["id"] = [id],
            ["repo"] = [repo],
        };
        if (fields is not null)
            foreach (var (k, v) in fields)
                row[k] = v.Length == 0 ? [""] : v;
        _file.Append(row);
    }

    public IReadOnlyList<Dictionary<string, string[]>> Rows(string? kind = null, string? id = null) =>
        [.. _file.ReadAll().Where(r => (kind is null || r["kind"][0] == kind) && (id is null || r["id"][0] == id))];

    public bool Has(string kind, string key) => _file.ReadAll().Any(r => r["kind"][0] == kind && r.TryGetValue("key", out var k) && k[0] == key);

    /// <summary>The landing's report, from its verdict line: id, repo, outcome, commit, tests run, mirror state, time. Null while there is no verdict.</summary>
    public string? Report(string id)
    {
        var v = Rows("verdict", id) is { Count: > 0 } rows ? rows[^1] : null;
        if (v is null)
            return null;
        string F(string k) => v.TryGetValue(k, out var x) ? string.Join(",", x) : "";
        var verdict = $"{F("at")} {F("repo")} {id} {F("outcome")} ({F("reason")}) commit={F("commit")} test-runs={F("test_runs")} mirror={F("mirror")}";
        return F("outcome") == "landed" ? string.Join('\n', Kept(id).Prepend(verdict)) : verdict;
    }

    /// <summary>What the last passing run of each check left: the build it ran on, its test counts and its SKIP lines.</summary>
    private IEnumerable<string> Kept(string id) => Rows("stage", id)
        .Where(r => r.ContainsKey("build"))
        .GroupBy(r => r["check"][0], StringComparer.Ordinal)
        .SelectMany(g =>
        {
            var row = g.Last();
            IEnumerable<string> Said(string key, string label) => row[key].Where(v => v.Length > 0).Select(v => $"    {label}: {v}");
            return Said("counts", "count").Concat(Said("skips", "skip")).Prepend($"  check {g.Key} build={row["build"][0]}");
        });
}
