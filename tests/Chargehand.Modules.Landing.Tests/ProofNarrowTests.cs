using Chargehand.Modules.Landing.Engine;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>The tcache/2 selector narrows auto covers before [extra] and never drops a unit's own file, harness globs or
/// tests/units.toml, matching bin/tcache.py so the landing service and the prover compute the same unit keys.</summary>
public sealed class ProofNarrowTests
{
    private static (IReadOnlyList<ProofUnit> Units, Dictionary<string, ProofFile> Files, Dictionary<string, string> Tree) Load(string toml, Dictionary<string, string> tree)
    {
        tree["tests/units.toml"] = toml;
        var files = tree.Keys.ToDictionary(p => p, p => new ProofFile("100644", new string('0', 40)), StringComparer.Ordinal);
        return (ProofUnits.LoadUnits(files, p => tree[p], ProofToml.Parse(toml)), files, tree);
    }

    [Fact]
    public void Narrow_drops_auto_and_declared_paths_before_extra_and_keeps_own_harness_and_units()
    {
        const string toml = """
            [proof]
            gate = true

            [[unit]]
            id = "scripts/test-a"
            run = "bash tests/scripts/test-a.sh"
            file = "tests/scripts/test-a.sh"
            covers = "auto"
            harness = ["tests/lib.sh"]

            [[unit]]
            id = "scripts/test-b"
            run = "bash tests/scripts/test-b.sh"
            file = "tests/scripts/test-b.sh"
            covers = ["shared.txt", "stacks/**"]

            [[unit]]
            id = "stack/test-ci"
            run = "bash stacks/ci/tests/test-ci.sh"
            file = "stacks/ci/tests/test-ci.sh"
            covers = ["stacks/**"]

            [narrow]
            "scripts/*" = ["stacks/**", "tests/scripts/test-a.sh", "tests/lib.sh", "tests/units.toml"]
            "stack/*" = ["stacks/**"]

            [extra]
            "scripts/test-a" = ["stacks/ci-dispatch/compose.yaml", "restored.txt"]
            """;
        var tree = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["tests/lib.sh"] = "x",
            ["tests/scripts/test-a.sh"] = "echo stacks/ci-dispatch/compose.yaml stacks/other/imported.yaml\n",
            ["tests/scripts/test-b.sh"] = "true\n",
            ["stacks/ci/tests/test-ci.sh"] = "true\n",
            ["stacks/ci-dispatch/compose.yaml"] = "x",
            ["stacks/other/imported.yaml"] = "x",
            ["shared.txt"] = "x",
            ["restored.txt"] = "x",
        };
        var (units, _, _) = Load(toml, tree);
        var a = units.Single(u => u.Id == "scripts/test-a");
        var b = units.Single(u => u.Id == "scripts/test-b");
        var ci = units.Single(u => u.Id == "stack/test-ci");

        Assert.Equal(["restored.txt", "stacks/ci-dispatch/compose.yaml", "tests/lib.sh", "tests/scripts/test-a.sh", "tests/units.toml"], a.Paths);
        Assert.Equal(["shared.txt", "tests/scripts/test-b.sh", "tests/units.toml"], b.Paths);
        Assert.Equal(["stacks/ci/tests/test-ci.sh", "tests/units.toml"], ci.Paths);
        Assert.Empty(ProofUnits.AffectedUnits(units, new HashSet<string> { "stacks/other/imported.yaml" }));
        Assert.Equal(["scripts/test-a"], ProofUnits.AffectedUnits(units, new HashSet<string> { "stacks/ci-dispatch/compose.yaml" }).Select(u => u.Id));
    }

    [Fact]
    public void Narrow_validation_rejects_unknown_ids_unmatched_patterns_bad_values_and_duplicate_tables()
    {
        const string unit = "[[unit]]\nid = \"u\"\nrun = \"r\"\nfile = \"a\"\ncovers = [\"a\"]\n";
        var tree = new Dictionary<string, string> { ["a"] = "x" };

        Assert.Throws<FormatException>(() => Load(unit + "[narrow]\n\"missing\" = [\"a\"]\n", tree));
        Assert.Throws<FormatException>(() => Load(unit + "[narrow]\n\"other/*\" = [\"a\"]\n", tree));
        Assert.Throws<FormatException>(() => Load(unit + "[narrow]\n\"u\" = \"a\"\n", tree));
        Assert.Throws<FormatException>(() => ProofToml.Parse("[narrow]\n\"a\" = [\"x\"]\n[narrow]\n\"b\" = [\"y\"]\n"));
    }
}
