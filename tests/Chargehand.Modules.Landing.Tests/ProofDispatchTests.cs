using Chargehand.Modules.Landing.Engine;

namespace Chargehand.Modules.Landing.Tests;

/// <summary><c>covers = "auto"</c> follows a script without an extension by its shebang, and follows nothing behind a script that
/// <c>[proof.dispatchers]</c> lists, matching bin/tcache.py so the landing service and the prover compute the same unit keys.</summary>
public sealed class ProofDispatchTests
{
    private const string Listed = "[proof.dispatchers]\n\"tools/ops\" = \"one verb per call\"\n\n";

    private static readonly Dictionary<string, string> Dispatched = new()
    {
        ["tests/t.sh"] = "tools/ops ps\n",
        ["tools/ops"] = "#!/bin/sh\n# see notes/why.txt\ncat \"$ROOT/host/remote.py\"\nls stacks/\n",
        ["notes/why.txt"] = "w",
        ["host/remote.py"] = "import deeper\n",
        ["host/deeper.py"] = "x",
        ["stacks/a.txt"] = "a",
    };

    private static string Unit(string own) => $"[[unit]]\nid = \"u\"\nrun = \"sh {own}\"\nfile = \"{own}\"\ncovers = \"auto\"\n";

    private static HashSet<string> Covers(string toml, Dictionary<string, string> tree, string own = "u.sh", string? symlink = null)
    {
        var all = new Dictionary<string, string>(tree, StringComparer.Ordinal) { ["tests/units.toml"] = toml + Unit(own) };
        var files = all.Keys.ToDictionary(p => p, p => new ProofFile(p == symlink ? "120000" : "100644", new string('0', 40)), StringComparer.Ordinal);
        var unit = Assert.Single(ProofUnits.LoadUnits(files, p => all[p], ProofToml.Parse(all["tests/units.toml"])));
        return [.. unit.Paths.Where(p => p != "tests/units.toml")];
    }

    [Theory]
    [InlineData("#!/usr/bin/env bash\npython3 \"$ROOT/host/remote.py\"\n", "host/remote.py")]
    [InlineData("#!/usr/bin/env python3\nimport helper\n", "bin/helper.py")]
    [InlineData("#!/opt/tools/bin/python3.12 -I\nimport helper\n", "bin/helper.py")]
    [InlineData("#!/usr/bin/env -S uv run --script\nimport helper\n", "bin/helper.py")]
    [InlineData("#!/usr/bin/env node\nimport { x } from './lib'\n", "bin/lib.js")]
    [InlineData("#!/usr/bin/ruby\ncat data/y.txt\n", "data/y.txt")]
    public void A_script_without_an_extension_is_followed_by_its_shebang(string script, string reached)
    {
        var tree = new Dictionary<string, string>
        {
            ["u.sh"] = "bin/tool\n",
            ["bin/tool"] = script,
            ["host/remote.py"] = "x",
            ["bin/helper.py"] = "x",
            ["bin/lib.js"] = "x",
            ["data/y.txt"] = "y",
        };

        Assert.Contains(reached, Covers("", tree));
    }

    /// <summary>The script holds one thing each language reads differently, so what gets covered tells which one it was read as.</summary>
    [Theory]
    [InlineData("/opt/python-tools/bin/runner", "")]
    [InlineData("/opt/node/bin/sh-runner", "")]
    [InlineData("/bin/zsh", "")]
    [InlineData("/usr/bin/env", "")]
    [InlineData("", "")]
    [InlineData("/usr/bin/env -S python3 -I", ".py")]
    [InlineData("/usr/bin/env -S uv run --script", ".py")]
    [InlineData("/usr/bin/env -Spython3", ".py")]
    [InlineData("/usr/bin/env -u X python3", ".py")]
    [InlineData("/opt/homebrew/bin/python3.12 -I", ".py")]
    [InlineData("/usr/bin/nodejs", ".js")]
    [InlineData("/usr/bin/env FOO=1 bash", ".sh")]
    [InlineData("/usr/bin/env\u001cpython3\u001f-I", ".py")] // white space to Python's str.split, so to tcache.py
    public void The_interpreter_is_read_by_its_file_name(string line, string extension) => AssertReadAs(line, extension);

    [Theory]
    [InlineData("[proof]\ndispatchers = [\"tools/ops\"]\n\n")]
    [InlineData("[proof]\ngate = true\ndispatchers = \"tools/ops\"\n\n")]
    public void A_dispatchers_key_under_proof_is_refused_by_name(string toml)
    {
        var doc = ProofToml.Parse(toml);

        foreach (var read in new Action[] { () => ProofUnits.GateEnabled(doc), () => Covers(toml, Dispatched, "tests/t.sh") })
            Assert.Contains("its own table, [proof.dispatchers]", Assert.Throws<FormatException>(read).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void No_more_of_a_first_line_is_read_than_Linux_reads() => AssertReadAs("/usr/bin/env " + new string(' ', 300) + "python3", "");

    private static void AssertReadAs(string line, string extension)
    {
        var tree = new Dictionary<string, string>
        {
            ["u.sh"] = "bin/tool\n",
            ["bin/tool"] = "#!" + line + "\nimport helper\nimport { x } from './lib'\n# data/hash/\n// data/slash/\n",
            ["bin/helper.py"] = "x",
            ["bin/lib.js"] = "x",
            ["data/hash/a.txt"] = "a",
            ["data/slash/b.txt"] = "b",
        };
        string[] read = extension switch
        {
            ".py" => ["bin/helper.py", "data/slash/b.txt"],
            ".js" => ["bin/lib.js", "data/hash/a.txt"],
            ".sh" => ["data/slash/b.txt"],
            _ => ["data/hash/a.txt", "data/slash/b.txt"],
        };

        Assert.Equal(read.Append("bin/tool").Append("u.sh").Order(StringComparer.Ordinal), Covers("", tree).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_listed_script_holds_back_even_when_it_is_the_units_own_file() =>
        Assert.Equal(["host/remote.py", "tools/ops"], Covers(Listed, Dispatched, "tools/ops").Order(StringComparer.Ordinal));

    [Fact]
    public void The_units_own_file_needs_no_extension() =>
        Assert.Contains("data/y.txt", Covers("", new() { ["tests/check"] = "#!/bin/sh\ncat data/y.txt\n", ["data/y.txt"] = "y" }, "tests/check"));

    [Fact]
    public void A_symlink_without_an_extension_is_followed_to_its_target() =>
        Assert.Contains("data/y.txt", Covers("", new()
        {
            ["u.sh"] = "bin/link\n",
            ["bin/link"] = "real.sh",
            ["bin/real.sh"] = "cat data/y.txt\n",
            ["data/y.txt"] = "y",
        }, symlink: "bin/link"));

    [Theory]
    [InlineData("#!/bin/bash")]
    [InlineData("#!/usr/bin/env python3")]
    public void A_directory_a_comment_names_is_not_read(string shebang) =>
        Assert.DoesNotContain("data/sets/a.txt", Covers("", new()
        {
            ["u.sh"] = "bin/tool\n",
            ["bin/tool"] = shebang + "\n# see data/sets/ for the shapes\n",
            ["data/sets/a.txt"] = "a",
        }));

    [Theory]
    [InlineData("see data/y.txt\n")]
    [InlineData("\uFEFF#!/bin/sh\ncat data/y.txt\n")]
    public void A_file_without_a_shebang_is_not_followed(string content) =>
        Assert.Equal(["notes/LICENSE", "u.sh"], Covers("", new() { ["u.sh"] = "cat notes/LICENSE\n", ["notes/LICENSE"] = content, ["data/y.txt"] = "y" })
            .Order(StringComparer.Ordinal));

    [Fact]
    public void A_listed_script_is_covered_with_what_it_names_and_nothing_behind_it() =>
        Assert.Equal(["host/remote.py", "tests/t.sh", "tools/ops"], Covers(Listed, Dispatched, "tests/t.sh").Order(StringComparer.Ordinal));

    [Fact]
    public void An_extra_target_is_added_to_what_the_listed_script_names() =>
        Assert.Contains("stacks/a.txt", Covers(Listed + "[extra]\n\"u\" = [\"stacks/a.txt\"]\n\n", Dispatched, "tests/t.sh"));

    [Fact]
    public void An_entry_with_no_file_holds_nothing_back()
    {
        var covered = Covers(Listed.Replace("tools/ops", "tools/gone", StringComparison.Ordinal), Dispatched, "tests/t.sh");

        Assert.Superset(new HashSet<string> { "host/deeper.py", "stacks/a.txt", "notes/why.txt" }, covered);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"  \"")]
    [InlineData("true")]
    public void An_entry_needs_a_reason(string reason)
    {
        var error = Assert.Throws<FormatException>(() => Covers(Listed.Replace("\"one verb per call\"", reason, StringComparison.Ordinal), Dispatched, "tests/t.sh"));

        Assert.Contains("tools/ops", error.Message, StringComparison.Ordinal);
    }
}
