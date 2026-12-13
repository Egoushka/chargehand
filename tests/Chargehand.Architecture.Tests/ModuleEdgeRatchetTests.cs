namespace Chargehand.Architecture.Tests;

/// <summary>
/// A ratchet on module-to-module project references. A change low in the graph rebuilds every module above it, so the
/// edges only come down: a new one must go through an interface in Chargehand.Contracts or Chargehand.Kernel instead.
/// The edges that exist today are in <c>ModuleEdges.baseline.txt</c>; deleting a line is the way to record progress.
/// </summary>
public class ModuleEdgeRatchetTests
{
    private const string ModulePrefix = "Chargehand.Modules.";
    private const string BaselineFile = "tests/Chargehand.Architecture.Tests/ModuleEdges.baseline.txt";
    private const string Arrow = " -> ";

    [Fact]
    public void No_new_module_to_module_reference()
    {
        var added = Difference(CurrentEdges(), BaselineEdges());

        Assert.True(
            added.Count == 0,
            $"New module-to-module ProjectReference, not in {BaselineFile}: {string.Join(", ", added)}. " +
            "Reach the other module through an interface in Chargehand.Contracts or Chargehand.Kernel; the baseline never gains a line.");
    }

    [Fact]
    public void Every_baseline_edge_still_exists()
    {
        var gone = Difference(BaselineEdges(), CurrentEdges());

        Assert.True(
            gone.Count == 0,
            $"Baseline edge with no ProjectReference behind it: {string.Join(", ", gone)}. " +
            $"The reference was removed, so delete its line from {BaselineFile} in the same change.");
    }

    [Fact]
    public void Baseline_edges_name_real_modules()
    {
        var known = Skeleton.ProjectFiles().Select(Skeleton.Name).ToHashSet(StringComparer.Ordinal);
        var unknown = BaselineEdges()
            .Where(e => !known.Contains(e.From) || !known.Contains(e.To) || !IsModule(e.From) || !IsModule(e.To))
            .Select(Format);

        Assert.Empty(unknown);
    }

    private static bool IsModule(string project) => project.StartsWith(ModulePrefix, StringComparison.Ordinal);

    private static string Format((string From, string To) edge) => $"{edge.From}{Arrow}{edge.To}";

    private static List<string> Difference(IEnumerable<(string From, string To)> left, IEnumerable<(string From, string To)> right)
    {
        var other = right.ToHashSet();
        return left.Where(e => !other.Contains(e)).OrderBy(e => e.From, StringComparer.Ordinal).ThenBy(e => e.To, StringComparer.Ordinal).Select(Format).ToList();
    }

    /// <summary>Every reference from one module project to another, read from the project files.</summary>
    private static HashSet<(string From, string To)> CurrentEdges() =>
        (from file in Skeleton.ProjectFiles()
         let source = Skeleton.Name(file)
         where IsModule(source)
         from target in Skeleton.References(file)
         where IsModule(target)
         select (source, target)).ToHashSet();

    private static HashSet<(string From, string To)> BaselineEdges() =>
        File.ReadAllLines(Path.Combine(Skeleton.Root, BaselineFile))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(ParseEdge)
            .ToHashSet();

    private static (string From, string To) ParseEdge(string line)
    {
        var parts = line.Split(Arrow, StringSplitOptions.TrimEntries);
        return parts.Length == 2 && parts.All(p => p.Length > 0)
            ? (parts[0], parts[1])
            : throw new FormatException($"{BaselineFile}: expected 'From{Arrow}To', got '{line}'.");
    }
}
