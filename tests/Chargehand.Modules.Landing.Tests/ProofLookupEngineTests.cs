using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Chargehand.Modules.Landing.Engine;
using Chargehand.Tests;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>The proof-lookup contract: RFC 8032 signatures, the tcache/2 selector and key, and the signed-record store over HTTP.
/// These are the parts that decide whether a landing may skip its checks, so every uncertain input must come out as a miss.</summary>
public sealed class ProofLookupEngineTests
{
    private const string PubB64 = "Py6M9u3wX/qCBUfFBpIl5XsbXQhOpxANNGZ9TYP8ZNU=";

    private static readonly Dictionary<string, (string Body, string Sig)> Signed = new(StringComparer.Ordinal)
    {
        ["image"] = ("eyJpbWFnZSI6InNoYTI1NjphYmMxMjMiLCJlbnYiOiJFTlYxMjMifQ==", "aKeXQ/DQMcmxnOlFiNTPgsgyPEm2tYIiH1dw/IUzPjPn6ntEPkGvEmnLfhNvazKTIAN4dtQX0avb6A8hRuW3CA=="),
        ["pass"] = ("eyJrZXkiOiJrMSIsInZlcmRpY3QiOiJwYXNzIiwibmV0d29ya2VkIjpmYWxzZSwidiI6Miwia2luZCI6InVuaXQiLCJjbGFpbWVkX3JlcG8iOiJvd25lci9hcHAifQ==", "Uz2amFlWk3g0vDEWc6oV9ZPO76XAqLi+RMKD7e91WMqoxKfcOW9BXECW0gx4G9MpgR5SaIfbGVlnzXABMHKQDw=="),
        ["fail"] = ("eyJrZXkiOiJrMSIsInZlcmRpY3QiOiJmYWlsIiwibmV0d29ya2VkIjpmYWxzZSwidiI6Miwia2luZCI6InVuaXQiLCJjbGFpbWVkX3JlcG8iOiJvd25lci9hcHAifQ==", "WE7zMe4vDzD1TsVxoAYBctQHOZWytJRw4tZA1Vgq9FDjrS/ntSHqk0amnJmCdu9I9Mv8LqbCF5nMjowZCiyjDg=="),
        ["wrong_repo"] = ("eyJrZXkiOiJrMSIsInZlcmRpY3QiOiJwYXNzIiwibmV0d29ya2VkIjpmYWxzZSwidiI6Miwia2luZCI6InVuaXQiLCJjbGFpbWVkX3JlcG8iOiJvd25lci9vdGhlciJ9", "sdQcLagS6XqiaNu6WXuHqox5h/GOBVU5k+5eWVYONF+nPkSGDdOFYZHj7qI8w7ALCwoJKBbkSu1pch7m/1qfAw=="),
        ["wrong_key"] = ("eyJrZXkiOiJvdGhlciIsInZlcmRpY3QiOiJwYXNzIiwibmV0d29ya2VkIjpmYWxzZSwidiI6Miwia2luZCI6InVuaXQiLCJjbGFpbWVkX3JlcG8iOiJvd25lci9hcHAifQ==", "jdmLko1iTWqkqlCUSMrWVdnhqfwboJAlzyJKTvMcMQ/n/da7BiylqekogIYskHdkilUMqRhqYYQG9nwEnVdHCg=="),
        ["networked"] = ("eyJrZXkiOiJrMSIsInZlcmRpY3QiOiJwYXNzIiwibmV0d29ya2VkIjp0cnVlLCJ2IjoyLCJraW5kIjoidW5pdCIsImNsYWltZWRfcmVwbyI6Im93bmVyL2FwcCJ9", "U01xPjH/3SV7HjBgg2Nl2wjn9IdcdkobahF3VBer0giFJi2VOwo0KsqJltZuAZIpUceDZe8C9iGStFmxZLOxCg=="),
        ["no_networked"] = ("eyJrZXkiOiJrMSIsInZlcmRpY3QiOiJwYXNzIiwidiI6Miwia2luZCI6InVuaXQiLCJjbGFpbWVkX3JlcG8iOiJvd25lci9hcHAifQ==", "fQMkBz7IRreDFb7IPTPQUyg9xDRd40ncNQupinb3lYa8td0eVuFTr8LPhkOZDBrX2PzX7trUmMlQMST+V6EtBQ=="),
        ["v1"] = ("eyJrZXkiOiJrMSIsInZlcmRpY3QiOiJwYXNzIiwibmV0d29ya2VkIjpmYWxzZSwidiI6MSwia2luZCI6InVuaXQiLCJjbGFpbWVkX3JlcG8iOiJvd25lci9hcHAifQ==", "6QzVaMCnaXZXbbJ8kEYwe8aT9mtchhzbC8LfDDuQhZcfsQCH91apUYmMElp8msh6cfy6XJ4bUNGs1DQuoVTrDA=="),
        ["attest"] = ("eyJrZXkiOiJrMSIsInZlcmRpY3QiOiJwYXNzIiwibmV0d29ya2VkIjpmYWxzZSwidiI6Miwia2luZCI6ImF0dGVzdCIsImNsYWltZWRfcmVwbyI6Im93bmVyL2FwcCJ9", "msQnnj75ZNVtTj8Ln3L5FlBcheqjMgH+psYpI+uUZ5u3+rfcL0gcNJpSTXP1MXh9mjlDaZK8+j6E0so41b0SBQ=="),
        ["bad_verdict"] = ("eyJrZXkiOiJrMSIsInZlcmRpY3QiOiJtYXliZSIsIm5ldHdvcmtlZCI6ZmFsc2UsInYiOjIsImtpbmQiOiJ1bml0IiwiY2xhaW1lZF9yZXBvIjoib3duZXIvYXBwIn0=", "8Rd1ToRBK6V/IhQ3VdUyZU3LcaB8+UV2487iGwUbX4J0g/vRLS75oAnA9dfWVfjsCENCOsKhCIXnyXsT8tA0Dw=="),
        // signed with a second throwaway key (OtherPub): claimed_repo spells the owner as GitHub does, "Egoushka/chargehand"
        ["owner_case"] = ("eyJrZXkiOiJrMSIsInZlcmRpY3QiOiJwYXNzIiwibmV0d29ya2VkIjpmYWxzZSwidiI6Miwia2luZCI6InVuaXQiLCJjbGFpbWVkX3JlcG8iOiJFZ291c2hrYS9jaGFyZ2VoYW5kIn0=", "9hzsLnZSoDSVTTuWXWaTJTu7rCY1ieMMaipmpf0bPWGIXj95VIQytCAuRy5U3vAA+EzU+qPJXWYmvrhkPGjXCw=="),
    };

    private static readonly byte[] Pub = Convert.FromBase64String(PubB64);
    private static readonly byte[] OtherPub = Convert.FromBase64String("S2d9wvbcm0Ugg8nZ+sk6WFlLKVDZ05eZkL87kSfIA6U=");

    [Fact]
    public void Ed25519_verifies_the_rfc8032_vectors()
    {
        var pub = Convert.FromHexString("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");
        var sig = Convert.FromHexString("e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b");

        Assert.True(Ed25519.Verify(pub, [], sig));
        Assert.False(Ed25519.Verify(pub, [1], sig));
        var badSig = sig.ToArray();
        badSig[0] ^= 1;
        Assert.False(Ed25519.Verify(pub, [], badSig));
    }

    [Fact]
    public void Ed25519_verifies_the_openssl_signed_fixture_and_rejects_tampering()
    {
        var body = Convert.FromBase64String(Signed["pass"].Body);
        var sig = Convert.FromBase64String(Signed["pass"].Sig);

        Assert.True(Ed25519.Verify(Pub, body, sig));
        Assert.False(Ed25519.Verify(Pub, body, Convert.FromBase64String(Signed["fail"].Sig)));
        Assert.False(Ed25519.Verify(Pub, "tampered"u8.ToArray(), sig));
        Assert.False(Ed25519.Verify(Pub.AsSpan(0, 31), body, sig));
        Assert.False(Ed25519.Verify(Pub, body, sig.AsSpan(0, 63)));
    }

    private const string TreeToml = """
        [[unit]]
        id = "lint"
        run = "bash tests/lint.sh"
        file = "tests/lint.sh"
        covers = ["scripts/**"]

        [[unit-set]]
        glob = "tests/test_*.py"
        run = "python3 {file}"
        prefix = "py/"
        covers = "auto"
        """;

    private static readonly Dictionary<string, string> Tree = new(StringComparer.Ordinal)
    {
        ["tests/lint.sh"] = "#!/bin/sh\nls scripts/\n",
        ["tests/test_a.py"] = "import helper\nprint('scripts/a.sh')\n",
        ["tests/helper.py"] = "X = 1\n",
        ["tests/test_b.py"] = "print('scripts/b.sh', 'lib/b.txt')\n",
        ["scripts/a.sh"] = "a\n",
        ["scripts/b.sh"] = "b\n",
        ["lib/b.txt"] = "b\n",
        ["README.md"] = "r\n",
    };

    private static IReadOnlyList<ProofUnit> Load(string toml, Dictionary<string, string> tree, bool includeUnitsFile = false)
    {
        var files = new Dictionary<string, ProofFile>(StringComparer.Ordinal);
        if (includeUnitsFile)
            files[ProofUnits.UnitsPath] = new ProofFile("100644", new string('0', 40));
        foreach (var path in tree.Keys)
            files[path] = new ProofFile(path == "tests/lint.sh" ? "100755" : "100644", new string('0', 40));
        return ProofUnits.LoadUnits(files, path => tree[path], ProofToml.Parse(toml));
    }

    private static IReadOnlyList<string> AutoPaths(Dictionary<string, string> tree, string unitFile = "u.sh")
    {
        var all = new Dictionary<string, string>(tree, StringComparer.Ordinal) { [unitFile] = tree[unitFile] };
        var toml = "[[unit]]\nid = \"u\"\nrun = \"bash " + unitFile + "\"\nfile = \"" + unitFile + "\"\ncovers = \"auto\"\n";
        return Load(toml, all).Single().Paths;
    }

    [Fact]
    public void Selector_matches_the_tcache_fixture_changes()
    {
        var units = Load(TreeToml, Tree, includeUnitsFile: true);

        Assert.Equal(["lint", "py/test_a", "py/test_b"], units.Select(u => u.Id).Order(StringComparer.Ordinal));
        Assert.Equal(["lint", "py/test_a"], ProofUnits.AffectedUnits(units, new HashSet<string> { "scripts/a.sh" }).Select(u => u.Id).Order(StringComparer.Ordinal));
        Assert.Equal(["py/test_a"], ProofUnits.AffectedUnits(units, new HashSet<string> { "tests/helper.py" }).Select(u => u.Id));
        Assert.Empty(ProofUnits.AffectedUnits(units, new HashSet<string> { "README.md" }));
        Assert.Equal(3, ProofUnits.AffectedUnits(units, new HashSet<string> { ProofUnits.UnitsPath }).Count);
    }

    [Fact]
    public void Unit_key_matches_the_dispatchers_fixed_vector_and_rejects_bad_framing()
    {
        static string Blob(string text)
        {
            var data = Encoding.UTF8.GetBytes(text);
#pragma warning disable CA5350 // git blob ids are defined as SHA1.
            return Convert.ToHexStringLower(SHA1.HashData([.. Encoding.UTF8.GetBytes($"blob {data.Length}\0"), .. data]));
#pragma warning restore CA5350
        }

        var files = new Dictionary<string, ProofFile>(StringComparer.Ordinal)
        {
            ["a.txt"] = new("100644", Blob("hello\n")),
            ["dir/b.sh"] = new("100755", Blob("#!/bin/sh\necho b\n")),
        };
        var unit = new ProofUnit("unit-a", "echo hi", ["dir/b.sh", "a.txt"], false, true);

        Assert.Equal("9a19492cd540f5d9a7089c7bd1650c3b216a0fe63aed3d97908b6888e21b7c08", ProofUnits.UnitKey(unit, files, "sha256:IMG", "ENV"));
        Assert.Equal("87da48117ae70e94f230d71a2b9dcbcf76441ea3c173d829b6a1c9a772bec6b3", ProofUnits.UnitKey(unit with { Git = true }, files, "sha256:IMG", "ENV"));
        Assert.NotEqual(ProofUnits.UnitKey(unit, files, "sha256:IMG", "ENV2"), ProofUnits.UnitKey(unit, files, "sha256:IMG", "ENV"));
        Assert.Throws<FormatException>(() => ProofUnits.UnitKey(unit with { Id = "a\nrun:b" }, files, "i", "e"));
        Assert.Throws<FormatException>(() => ProofUnits.UnitKey(unit with { Paths = ["a\0b"] }, files, "i", "e"));
        Assert.Throws<FormatException>(() => ProofUnits.UnitKey(unit with { Paths = [] }, files, "i", "e"));
    }

    [Fact]
    public void Auto_covers_follows_paths_imports_comments_packages_and_keeps_unsure_text_wide()
    {
        Assert.Contains(".gitattributes", AutoPaths(new Dictionary<string, string> { ["u.sh"] = "awk '{print}' .gitattributes\n", [".gitattributes"] = "x" }));
        Assert.Contains("stacks/a/pull.sh", AutoPaths(new Dictionary<string, string> { ["u.sh"] = "sh \"$REPO_ROOT/stacks/a/pull.sh\"\n", ["stacks/a/pull.sh"] = "x" }));
        var dir = AutoPaths(new Dictionary<string, string> { ["u.sh"] = "cd \"$ROOT/stacks/mono\" && python3 test_sync.py\n", ["stacks/mono/test_sync.py"] = "x", ["stacks/other/y"] = "y" });
        Assert.Contains("stacks/mono/test_sync.py", dir);
        Assert.DoesNotContain("stacks/other/y", dir);
        Assert.DoesNotContain("tests/a.txt", AutoPaths(new Dictionary<string, string> { ["u.sh"] = "echo tests\n", ["tests/a.txt"] = "x" }));
        Assert.Contains("data/y.txt", AutoPaths(new Dictionary<string, string> { ["u.sh"] = "bash lib/x.sh\n", ["lib/x.sh"] = "cat data/y.txt\nls lib/\n", ["data/y.txt"] = "y" }));

        var big = Enumerable.Range(0, 30).ToDictionary(i => $"packages/other/f{i}.ts", _ => "x");
        big["packages/ui/a.ts"] = "export const a = 1\n";
        big["tools/m.ts"] = "// a fake daemon speaking packages/protocol, see packages/\n/* also packages/other/ here */\nimport { a } from \"../packages/ui/a.ts\"\nconst u = \"http://x/y\" // trailing packages/\n";
        var commented = AutoPaths(big, "tools/m.ts");
        Assert.Equal(["packages/ui/a.ts", "tools/m.ts"], commented.Order(StringComparer.Ordinal));

        var codeDir = AutoPaths(new Dictionary<string, string> { ["tools/m.ts"] = "const d = \"packages/other/\"; // packages/ui/\nreadFileSync(`packages/other`)\n", ["packages/other/f3.ts"] = "x", ["packages/ui/a.ts"] = "x" }, "tools/m.ts");
        Assert.Contains("packages/other/f3.ts", codeDir);
        Assert.DoesNotContain("packages/ui/a.ts", codeDir);

        Assert.Contains("tests/t", AutoPaths(new Dictionary<string, string> { ["u.sh"] = "# packages/ is read below\nls tests/\necho 'a # b' \"c # packages/other/\"\n", ["tests/t"] = "x" }));
        var wide = AutoPaths(new Dictionary<string, string> { ["u.sh"] = "echo it's\n# packages/other/\n" }.Concat(Enumerable.Range(0, 30).Select(i => new KeyValuePair<string, string>($"packages/other/f{i}.ts", "x"))).ToDictionary(p => p.Key, p => p.Value));
        Assert.Contains("packages/other/f1.ts", wide);
        Assert.Contains("data/y.txt", AutoPaths(new Dictionary<string, string> { ["u.ts"] = "// reads data/y.txt\n", ["data/y.txt"] = "y" }, "u.ts"));
        Assert.Contains("packages/core/src/i.ts", AutoPaths(new Dictionary<string, string>
        {
            ["packages/core/package.json"] = "{\"name\": \"@w/core\"}",
            ["packages/core/src/i.ts"] = "x",
            ["packages/other/o.ts"] = "o",
            ["u.test.ts"] = "import { a } from \"@w/core\"\nvi.mock(\"./m\")\nconst c = require(\"./cfg\")\n",
            ["m.ts"] = "m",
            ["cfg.json"] = "{}",
        }, "u.test.ts"));
    }

    [Fact]
    public void Purity_is_derived_from_the_unit_and_manifests_and_declared_pure_wins()
    {
        static ProofUnit One(Dictionary<string, string> tree, string run = "bash t.sh", string? extra = null)
        {
            var toml = "[[unit]]\nid = \"u\"\nrun = \"" + run + "\"\nfile = \"t.sh\"\ncovers = \"auto\"\n" + (extra ?? "");
            tree["tests/units.toml"] = toml;
            var files = tree.Keys.ToDictionary(p => p, _ => new ProofFile("100644", new string('0', 40)), StringComparer.Ordinal);
            return ProofUnits.LoadUnits(files, p => tree[p], ProofToml.Parse(toml)).Single();
        }

        Assert.False(One(new Dictionary<string, string> { ["t.sh"] = "cd stacks/app && go test ./...\n", ["stacks/app/go.mod"] = "module a\n\ngo 1.26\n\nrequire github.com/x/y v1.2.3\n" }).Pure);
        Assert.True(One(new Dictionary<string, string> { ["t.sh"] = "cd stacks/app && go test ./...\n", ["stacks/app/go.mod"] = "module a\n\ngo 1.23\n" }).Pure);
        Assert.True(One(new Dictionary<string, string> { ["t.sh"] = "grep -q 'npm ci' stage.sh\n", ["stage.sh"] = "x", ["package.json"] = "{\"dependencies\": {\"a\": \"1\"}}" }).Pure);
        Assert.False(One(new Dictionary<string, string> { ["t.sh"] = "docker run --rm img validate\n" }).Pure);
        Assert.False(One(new Dictionary<string, string> { ["t.sh"] = "t() {\n  uv run --quiet --with pytest==8.3.4 python -m pytest -q x.py\n}\n" }).Pure);
        Assert.False(One(new Dictionary<string, string> { ["t.sh"] = "uvx ruff check .\n" }).Pure);
        Assert.True(One(new Dictionary<string, string> { ["t.sh"] = "echo 'uv run --with pytest'\n" }).Pure);
        Assert.True(One(new Dictionary<string, string> { ["t.sh"] = "docker compose config\necho 'docker run'\n" }).Pure);
        Assert.False(One(new Dictionary<string, string> { ["t.sh"] = "cd stacks/app && go test ./...\n", ["stacks/app/go.mod"] = "module a\n\ngo 1.27\n", ["stacks/ci/runner/Dockerfile"] = "ARG GO124=1.24.13\nARG GO125=1.25.14\n" }).Pure);
        Assert.True(One(new Dictionary<string, string> { ["t.sh"] = "go test\n", ["go.mod"] = "module a\nrequire github.com/x/y v1.2.3\n" }, extra: "pure = true\n").Pure);
    }

    [Fact]
    public void Rules_extra_impure_harness_text_filters_and_fail_closed_parsing()
    {
        var toml = """
            impure = ["bad"]

            [proof]
            gate = true

            [[unit]]
            id = "one"
            run = "bash one.sh"
            file = "a.sh"
            covers = ["a.sh"]
            harness = ["h/*.txt"]

            [extra]
            "one" = ["extra/**"]

            [[unit-set]]
            glob = "tests/*.py"
            run = "python3 {file}"
            prefix = "py/"
            covers = "auto"
            text_match = "^# /// script"
            """;
        var tree = new Dictionary<string, string>
        {
            ["a.sh"] = "x",
            ["h/x.txt"] = "x",
            ["extra/e.txt"] = "x",
            ["tests/units.toml"] = toml,
            ["tests/a.py"] = "# /// script\nprint(1)\n",
            ["tests/b.py"] = "print(2)\n",
        };
        var doc = ProofToml.Parse(toml);
        Assert.True(ProofUnits.GateEnabled(doc));
        var units = ProofUnits.LoadUnits(tree.Keys.ToDictionary(p => p, p => new ProofFile("100644", new string('0', 40)), StringComparer.Ordinal), p => tree[p], doc);
        var one = units.Single(u => u.Id == "one");
        Assert.Contains("h/x.txt", one.Paths);
        Assert.Contains("extra/e.txt", one.Paths);
        Assert.Contains("tests/units.toml", one.Paths);
        Assert.Equal(["py/a"], units.Where(u => u.Id != "one").Select(u => u.Id));

        var impure = ProofToml.Parse("impure = [\"u\"]\n[[unit]]\nid = \"u\"\nrun = \"r\"\nfile = \"a\"\ncovers = [\"a\"]\n");
        Assert.False(ProofUnits.LoadUnits(new Dictionary<string, ProofFile> { ["a"] = new("100644", new string('0', 40)) }, _ => "x", impure).Single().Pure);

        Assert.Throws<FormatException>(() => ProofUnits.GateEnabled(ProofToml.Parse("[proof]\ngate = true\nextra = 1\n")));
        Assert.Throws<FormatException>(() => ProofUnits.GateEnabled(ProofToml.Parse("[proof]\ngate = \"true\"\n")));
        Assert.Throws<FormatException>(() => ProofUnits.LoadUnits(new Dictionary<string, ProofFile> { ["a"] = new("100644", new string('0', 40)) },
            _ => "x", ProofToml.Parse("[[unit]]\nid = \"u\"\nrun = \"r\"\ncovers = \"bogus\"\n")));
        Assert.Throws<FormatException>(() => ProofUnits.LoadUnits(new Dictionary<string, ProofFile> { ["a"] = new("100644", new string('0', 40)) },
            _ => "x", ProofToml.Parse("[[unit]]\nid = \"u\"\nrun = \"r\"\ncovers = [\"a\"]\nunknown = 1\n")));
        Assert.Throws<FormatException>(() => ProofUnits.LoadUnits(new Dictionary<string, ProofFile> { ["a"] = new("100644", new string('0', 40)) },
            _ => "x", ProofToml.Parse("[[unit]]\nid = \"u\"\nrun = \"r\"\ncovers = [\"a\"]\n[[unit]]\nid = \"u\"\nrun = \"r\"\ncovers = [\"a\"]\n")));
        Assert.Throws<FormatException>(() => ProofToml.Parse("[[unit]]\nid = \"u\"\nbad = [\"a\" \"b\"]\n"));
        Assert.Throws<FormatException>(() => ProofToml.Parse("[[unit]]\nid = \"u\"\nbad = {a = 1,}\n"));

        var workflow = ProofToml.Parse("""
            [proof]
            gate = true

            [[unit]]
            id = "u"
            run = "r"
            file = "a"
            covers = ["a"]

            [workflow.dropped]
            "Install zsh" = "runner provisioning"

            [workflow.retire_blocked]
            ".github/workflows/tests.yml" = "merge train dispatches it"
            """);
        Assert.True(ProofUnits.GateEnabled(workflow));
        Assert.Equal("runner provisioning", ProofToml.String(workflow.Workflow["workflow.dropped"], "Install zsh"));
        Assert.Equal("merge train dispatches it", ProofToml.String(workflow.Workflow["workflow.retire_blocked"], ".github/workflows/tests.yml"));
        Assert.Throws<FormatException>(() => ProofToml.Parse("[workflow.dropped]\n\"a\" = \"x\"\n[workflow.dropped]\n\"b\" = \"y\"\n"));
        Assert.Throws<FormatException>(() => ProofToml.Parse("[workflow.retire_blocked]\n\"a\" = \"x\"\n[workflow.retire_blocked]\n\"b\" = \"y\"\n"));
        Assert.Throws<FormatException>(() => ProofToml.Parse("[workflow.dropped]\n\"a\" = 1\n"));
        Assert.Throws<FormatException>(() => ProofToml.Parse("[workflow.retire_blocked]\n\"a\" = true\n"));
        Assert.Throws<FormatException>(() => ProofToml.Parse("[workflow.dropped]\n\"a\" = \"x\"\n\"a\" = \"y\"\n"));
    }

    private static byte[] Pb(int field, int wire, byte[] value)
    {
        var tag = Varint((ulong)(field << 3 | wire));
        if (wire != 2)
            return [.. tag, .. value];
        return [.. tag, .. Varint((ulong)value.Length), .. value];
    }

    private static byte[] Varint(ulong value)
    {
        var bytes = new List<byte>();
        while (true)
        {
            var b = (byte)(value & 0x7f);
            value >>= 7;
            bytes.Add(value == 0 ? b : (byte)(b | 0x80));
            if (value == 0)
                return [.. bytes];
        }
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private sealed class Store
    {
        private readonly Dictionary<string, (int Status, byte[] Body)> _routes = new(StringComparer.Ordinal);

        public void Route(string path, int status, byte[] body) => _routes[path] = (status, body);

        public void Prover(string pubB64, string imageBody = "image")
        {
            Route("/attest/pubkey", 200, Utf8($"{{\"ed25519\":\"{pubB64}\"}}"));
            Route("/attest/image", 200, Utf8($"{{\"body\":\"{Signed[imageBody].Body}\",\"sig\":\"{Signed[imageBody].Sig}\"}}"));
        }

        public HttpProofRecords Records(string? pinFile = null) =>
            new(new HttpClient(new Handler(_routes)), "http://store.test", "http://prover.test", pinFile ?? Path.Combine(Path.GetTempPath(), "proof-pin-" + Guid.NewGuid().ToString("N")));

        public string PutRecord(string key, string bodyName, bool forge = false, bool tamperCas = false, bool badProtobuf = false)
        {
            var raw = Utf8($"{{\"body\":\"{Signed[bodyName].Body}\",\"sig\":\"{(forge ? Signed["fail"].Sig : Signed[bodyName].Sig)}\"}}");
            var hash = Convert.ToHexStringLower(SHA256.HashData(raw));
            byte[] cas = tamperCas ? [.. raw, (byte)' '] : raw;
            Route("/cas/" + hash, 200, cas);
            if (badProtobuf)
            {
                Route("/ac/" + key, 200, [0x1a, 0x02, 0xff, 0xff]);
                return hash;
            }
            var digest = Pb(1, 2, Utf8(hash));
            byte[] fileNode = [.. Pb(1, 2, Utf8("record.json")), .. Pb(2, 2, digest)];
            var action = Pb(2, 2, fileNode);
            Route("/ac/" + key, 200, action);
            return hash;
        }

        public void NotFound(string key) => Route("/ac/" + key, 404, []);

        private sealed class Handler(Dictionary<string, (int Status, byte[] Body)> routes) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var path = request.RequestUri!.AbsolutePath;
                if (!routes.TryGetValue(path, out var route))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)route.Status) { Content = new ByteArrayContent(route.Body) });
            }
        }
    }

    [Fact]
    public async Task Signed_store_record_lookup_returns_pass_fail_and_treats_every_uncertain_shape_as_missing()
    {
        var store = new Store();
        store.PutRecord("k1", "pass");
        var records = store.Records();

        Assert.Equal(ProofRecord.Pass, await records.LookupAsync("k1", "owner/app", Pub, CancellationToken.None));
        store.PutRecord("k1", "fail");
        Assert.Equal(ProofRecord.Red, await records.LookupAsync("k1", "owner/app", Pub, CancellationToken.None));
        Assert.Equal(ProofRecord.Missing, await records.LookupAsync("nope", "owner/app", Pub, CancellationToken.None));

        foreach (var body in new[] { "wrong_repo", "wrong_key", "networked", "no_networked", "v1", "attest", "bad_verdict" })
        {
            store.PutRecord("k1", body);
            Assert.Equal(ProofRecord.Missing, await records.LookupAsync("k1", "owner/app", Pub, CancellationToken.None));
        }
        store.PutRecord("k1", "pass", forge: true);
        Assert.Equal(ProofRecord.Missing, await records.LookupAsync("k1", "owner/app", Pub, CancellationToken.None));
        store.PutRecord("k1", "pass", tamperCas: true);
        Assert.Equal(ProofRecord.Missing, await records.LookupAsync("k1", "owner/app", Pub, CancellationToken.None));
        store.PutRecord("k1", "pass", badProtobuf: true);
        Assert.Equal(ProofRecord.Missing, await records.LookupAsync("k1", "owner/app", Pub, CancellationToken.None));
    }

    [Fact]
    public async Task A_record_counts_for_its_repository_however_the_owner_and_name_are_capitalised()
    {
        var store = new Store();
        store.PutRecord("k1", "owner_case");
        var records = store.Records();

        Assert.Equal(ProofRecord.Pass, await records.LookupAsync("k1", "egoushka/chargehand", OtherPub, CancellationToken.None));
        Assert.Equal(ProofRecord.Missing, await records.LookupAsync("k1", "egoushka/other", OtherPub, CancellationToken.None));
        Assert.Equal(ProofRecord.Missing, await records.LookupAsync("k1", "egoushka/chargehand", Pub, CancellationToken.None));
    }

    [Fact]
    public async Task Image_statement_is_verified_and_the_public_key_is_pinned_and_a_change_is_refused()
    {
        using var dir = new TempDir();
        var pin = Path.Combine(dir.Path, "cache", "pubkey");
        var store = new Store();
        store.Prover(PubB64);
        var records = store.Records(pin);

        var image = await records.ImageAsync(CancellationToken.None);

        Assert.Equal(("sha256:abc123", "ENV123"), (image.Image, image.Env));
        Assert.Equal(Pub, image.PublicKey);
        Assert.Equal(PubB64, File.ReadAllText(pin).Trim());
        var loaded = store.Records(pin);
        Assert.Equal("ENV123", (await loaded.ImageAsync(CancellationToken.None)).Env);

        var other = Convert.ToBase64String(Convert.FromHexString("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a"));
        store.Prover(other);
        await Assert.ThrowsAsync<ProofUnavailable>(() => loaded.ImageAsync(CancellationToken.None));

        var unsigned = new Store();
        unsigned.Prover(PubB64);
        unsigned.Route("/attest/image", 200, Utf8($"{{\"body\":\"{Signed["pass"].Body}\",\"sig\":\"{Signed["pass"].Sig}\"}}"));
        await Assert.ThrowsAsync<ProofUnavailable>(() => unsigned.Records().ImageAsync(CancellationToken.None));
    }
}
