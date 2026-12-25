using System.Diagnostics;
using System.Text.Json;
using Chargehand.Modules.Landing.Engine;
using Xunit.Abstractions;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>The C# selector against bin/tcache.py on real repositories' committed <c>tests/units.toml</c>: the same units, the same
/// purity, the same covered paths and the same keys. The files belong to other repositories and are not copied here, so the check needs
/// <c>LANDING_PARITY_TCACHE</c> (path to tcache.py) and <c>LANDING_PARITY_REPOS</c> (checkouts, separated by the path separator,
/// each at <c>origin/main</c> unless it ends in <c>@rev</c>) and is reported as skipped without them.</summary>
public sealed class ProofParityTests(ITestOutputHelper log)
{
    private const string Rev = "origin/main";
    private const string Image = "image";
    private const string Env = "env";

    private const string Reference = """
        import json, sys
        sys.path.insert(0, sys.argv[1])
        import tcache
        repo, rev, image, env = sys.argv[2:6]
        files = tcache.tree_files(repo, rev)
        blobs = tcache.BlobReader(repo)
        cat = lambda p: blobs.get(files[p][1]).decode("utf-8", "surrogateescape")
        # the units text stands for main's, as in ws prove: [proof.dispatchers] is read only from it
        for u in tcache.load_units(files, cat, cat("tests/units.toml")):
            print(json.dumps([u.id, u.pure, tcache.unit_key(u, files, image, env), sorted(u.paths)]))
        """;

    [ParityFact]
    public async Task Units_purity_covers_and_keys_match_tcache_on_the_real_files()
    {
        var tcache = Environment.GetEnvironmentVariable(ParityFactAttribute.Tcache)!;
        var repos = Environment.GetEnvironmentVariable(ParityFactAttribute.Repos)!;
        var scans = new ProofUnits.ScanCache(100L << 20);
        foreach (var entry in repos.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var at = entry.LastIndexOf('@');
            var (dir, rev) = at < 0 ? (entry, Rev) : (entry[..at], entry[(at + 1)..]);
            var expected = await ReferenceAsync(Path.GetDirectoryName(Path.GetFullPath(tcache))!, dir, rev);
            Assert.NotEmpty(expected);
            var actual = expected;
            // Parsed afresh, then filling the cache, then answered from it: the lookup loads two trees through one cache.
            foreach (var cache in new[] { null, scans, scans })
            {
                actual = await PortAsync(dir, rev, cache);
                Assert.Equal(expected.Select(u => u.Line), actual.Select(u => u.Line));
            }
            log.WriteLine($"{Path.GetFileName(dir)} at {rev}: {actual.Count} units, {actual.Sum(u => u.Covered)} covered paths, identical");
        }
    }

    private static (string Line, int Covered) Row(string id, bool pure, string key, IReadOnlyList<string> paths) =>
        ($"{id} pure={pure} {key} {string.Join('|', paths)}", paths.Count);

    private static async Task<List<(string Line, int Covered)>> PortAsync(string dir, string rev, ProofUnits.ScanCache? scans)
    {
        var repo = new ServiceRepo(dir, "main");
        var files = await ProofUnits.ReadTreeAsync(repo, rev, CancellationToken.None);
        using var blobs = new ProofUnits.BlobReader(repo);
        var doc = ProofToml.Parse(blobs.TextStrict(files[ProofUnits.UnitsPath].Sha));
        return [.. ProofUnits.LoadUnits(files, p => blobs.Text(files[p].Sha), doc, scans)
            .Select(u => Row(u.Id, u.Pure, ProofUnits.UnitKey(u, files, Image, Env), u.Paths))
            .OrderBy(u => u.Line, StringComparer.Ordinal)];
    }

    private static async Task<List<(string Line, int Covered)>> ReferenceAsync(string bin, string dir, string rev)
    {
        var psi = new ProcessStartInfo("python3") { RedirectStandardOutput = true };
        foreach (var arg in new[] { "-I", "-c", Reference, bin, dir, rev, Image, Env })
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        var rows = new List<(string Line, int Covered)>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            using var row = JsonDocument.Parse(line);
            var paths = row.RootElement[3].EnumerateArray().Select(p => p.GetString()!).ToList();
            rows.Add(Row(row.RootElement[0].GetString()!, row.RootElement[1].GetBoolean(), row.RootElement[2].GetString()!, paths));
        }
        return [.. rows.OrderBy(u => u.Line, StringComparer.Ordinal)];
    }
}

/// <summary>A fact that shows as skipped, not passed, on a machine without the other repositories.</summary>
internal sealed class ParityFactAttribute : FactAttribute
{
    public const string Tcache = "LANDING_PARITY_TCACHE";
    public const string Repos = "LANDING_PARITY_REPOS";

    public ParityFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Tcache)) || string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Repos)))
            Skip = $"set {Tcache} and {Repos} to compare with tcache.py";
    }
}
