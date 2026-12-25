using System.Diagnostics;
using System.Text.Json;
using Chargehand.Modules.Landing.Engine;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>The C# selector against bin/tcache.py on real repositories' committed <c>tests/units.toml</c>: the same units, the same
/// purity and the same keys. The files belong to other repositories and are not copied here, so the check needs
/// <c>LANDING_PARITY_TCACHE</c> (path to tcache.py) and <c>LANDING_PARITY_REPOS</c> (checkouts, separated by the path separator)
/// and is reported as skipped without them.</summary>
public sealed class ProofParityTests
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
        for u in tcache.load_units(files, cat):
            print(json.dumps([u.id, u.pure, tcache.unit_key(u, files, image, env)]))
        """;

    [ParityFact]
    public async Task Units_purity_and_keys_match_tcache_on_the_real_files()
    {
        var tcache = Environment.GetEnvironmentVariable(ParityFactAttribute.Tcache)!;
        var repos = Environment.GetEnvironmentVariable(ParityFactAttribute.Repos)!;
        foreach (var dir in repos.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var expected = await ReferenceAsync(Path.GetDirectoryName(Path.GetFullPath(tcache))!, dir);
            var actual = await PortAsync(dir);
            Assert.NotEmpty(expected);
            Assert.Equal(expected, actual);
        }
    }

    private static async Task<List<string>> PortAsync(string dir)
    {
        var repo = new ServiceRepo(dir, "main");
        var files = await ProofUnits.ReadTreeAsync(repo, Rev, CancellationToken.None);
        using var blobs = new ProofUnits.BlobReader(repo);
        var doc = ProofToml.Parse(blobs.TextStrict(files[ProofUnits.UnitsPath].Sha));
        return [.. ProofUnits.LoadUnits(files, p => blobs.Text(files[p].Sha), doc)
            .Select(u => $"{u.Id} pure={u.Pure} {ProofUnits.UnitKey(u, files, Image, Env)}")
            .Order(StringComparer.Ordinal)];
    }

    private static async Task<List<string>> ReferenceAsync(string bin, string dir)
    {
        var psi = new ProcessStartInfo("python3") { RedirectStandardOutput = true };
        foreach (var arg in new[] { "-I", "-c", Reference, bin, dir, Rev, Image, Env })
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        var rows = new List<string>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            using var row = JsonDocument.Parse(line);
            rows.Add($"{row.RootElement[0].GetString()} pure={row.RootElement[1].GetBoolean()} {row.RootElement[2].GetString()}");
        }
        rows.Sort(StringComparer.Ordinal);
        return rows;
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
