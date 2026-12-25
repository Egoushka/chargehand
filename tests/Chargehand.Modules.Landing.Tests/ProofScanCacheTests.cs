using System.Security.Cryptography;
using System.Text;
using Chargehand.Modules.Landing.Engine;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>A parsed script is kept by blob id, so two loads share the parse of what they share and never anything the tree decides.</summary>
public sealed class ProofScanCacheTests
{
    private const string Toml = "[[unit]]\nid = \"u\"\nrun = \"sh u.sh\"\nfile = \"u.sh\"\ncovers = \"auto\"\npure = true\n";

    private static string BlobId(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static IReadOnlyList<string> Covers(ProofUnits.ScanCache cache, Dictionary<string, string> tree, string toml = Toml)
    {
        var files = tree.Keys.ToDictionary(p => p, p => new ProofFile("100644", BlobId(tree[p])), StringComparer.Ordinal);
        var unit = Assert.Single(ProofUnits.LoadUnits(files, p => tree[p], ProofToml.Parse(toml), cache));
        return unit.Paths;
    }

    [Fact]
    public void A_changed_blob_is_not_answered_from_the_old_entry()
    {
        var cache = new ProofUnits.ScanCache(1 << 20);
        var tree = new Dictionary<string, string> { ["u.sh"] = "cat one.txt\n", ["one.txt"] = "1", ["two.txt"] = "2" };
        Assert.Equal(["one.txt", "u.sh"], Covers(cache, tree));

        tree["u.sh"] = "cat two.txt\n";

        Assert.Equal(["two.txt", "u.sh"], Covers(cache, tree));
    }

    [Fact]
    public void What_a_blob_names_is_looked_up_again_in_each_tree()
    {
        var cache = new ProofUnits.ScanCache(1 << 20);
        var tree = new Dictionary<string, string> { ["u.sh"] = "cat one.txt later.txt data/\n", ["one.txt"] = "1" };
        Assert.Equal(["one.txt", "u.sh"], Covers(cache, tree));

        tree["later.txt"] = "l";
        tree["data/a"] = "a";
        tree.Remove("one.txt");

        Assert.Equal(["data/a", "later.txt", "u.sh"], Covers(cache, tree));
        Assert.Equal(1, cache.Count); // one script, parsed once
    }

    [Fact]
    public void One_blob_read_as_two_languages_is_parsed_for_each()
    {
        var cache = new ProofUnits.ScanCache(1 << 20);
        const string Same = "import helper\n";
        var tree = new Dictionary<string, string> { ["u.sh"] = "cat a.sh b.py\n", ["a.sh"] = Same, ["b.py"] = Same, ["helper.py"] = "x" };

        Assert.Contains("helper.py", Covers(cache, tree));
        tree.Remove("b.py");
        tree["u.sh"] = "cat a.sh\n";

        Assert.DoesNotContain("helper.py", Covers(cache, tree));
    }

    [Fact]
    public void One_blob_in_two_directories_names_the_files_beside_each()
    {
        var cache = new ProofUnits.ScanCache(1 << 20);
        var tree = new Dictionary<string, string>
        {
            ["u.sh"] = "a/run.sh b/run.sh\n",
            ["a/run.sh"] = "cat near.txt\n",
            ["b/run.sh"] = "cat near.txt\n",
            ["a/near.txt"] = "a",
            ["b/near.txt"] = "b",
        };

        Assert.Equal(["a/near.txt", "a/run.sh", "b/near.txt", "b/run.sh", "u.sh"], Covers(cache, tree));
    }

    [Fact]
    public void The_cache_stays_within_two_budgets()
    {
        var cache = new ProofUnits.ScanCache(2000);
        for (var i = 0; i < 100; i++)
            Covers(cache, new Dictionary<string, string> { ["u.sh"] = $"cat one two three {i}\n" });

        Assert.InRange(cache.Count, 1, 8); // a hundred parses of some 600 bytes each went in
    }

    [Fact]
    public void Paths_sort_as_their_utf8_bytes_do()
    {
        // U+E000 and U+FF5E sit above the surrogates in UTF-16 and below them in UTF-8.
        string[] names = ["b\U0001F600", "b\uFF5E", "b\uE000", "b\uD7FF", "b\u00E9", "bz", "b", "b\U00010000", "a\U0001F600z"];
        var tree = names.ToDictionary(n => n, n => n);
        tree["u.sh"] = "";

        var sorted = Covers(new ProofUnits.ScanCache(1 << 20), tree,
            "[[unit]]\nid = \"u\"\nrun = \"true\"\ncovers = [\"*\"]\npure = true\n");

        Assert.Equal(tree.Keys.Order(Comparer<string>.Create((x, y) => Encoding.UTF8.GetBytes(x).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(y)))), sorted);
    }
}
