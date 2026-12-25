namespace Chargehand.Modules.Landing.Engine;

internal static partial class ProofUnits
{
    private const string SymlinkMode = "120000";

    /// <summary>The paths <c>[proof] unchecked</c> declares as needing no check: the same globs as <c>covers</c> (an exact path, a directory, <c>*</c>,
    /// <c>?</c>, <c>**</c>), matched against both trees so a removed path can be declared too.</summary>
    public static HashSet<string> Unchecked(ProofToml doc, Dictionary<string, ProofFile> baseFiles, Dictionary<string, ProofFile> files)
    {
        var either = new Dictionary<string, ProofFile>(baseFiles, StringComparer.Ordinal);
        foreach (var (path, file) in files)
            either[path] = file;
        return Expand(ProofToml.Strings(doc.Proof, "unchecked"), either);
    }

    /// <summary>The units a change needs, selected on both sides. The merged tree alone cannot see a path that is gone, so main's units
    /// select too, and each one is returned as the merged tree defines it, which is what a record has to prove and what has to be pure.
    /// A path no unit covers has no record to speak for it, unless it is in <paramref name="declared"/>. Main's units speak for a path only
    /// when the merged tree no longer has it: a file that stays and lost its cover is covered by no unit. A non-null <c>Unresolved</c> says
    /// why the change cannot be narrowed to units; the caller then runs the full check.</summary>
    public static (IReadOnlyList<ProofUnit> Units, string? Unresolved) SelectUnits(IReadOnlyList<ProofUnit> before, IReadOnlyList<ProofUnit> after,
        Dictionary<string, ProofFile> baseFiles, Dictionary<string, ProofFile> files, IReadOnlySet<string> changed, IReadOnlySet<string> declared)
    {
        var removed = before.SelectMany(u => u.Paths).Where(path => !files.ContainsKey(path));
        var known = after.SelectMany(u => u.Paths).Concat(removed).Concat(declared).ToHashSet(StringComparer.Ordinal);
        var unseen = changed.Order(StringComparer.Ordinal).Select(path => Unselectable(path, known, baseFiles, files)).FirstOrDefault(why => why is not null);
        if (unseen is not null)
            return ([], unseen);
        var was = AffectedUnits(before, changed);
        var now = AffectedUnits(after, changed);
        var merged = after.ToDictionary(u => u.Id, StringComparer.Ordinal);
        var gone = was.Where(u => !merged.ContainsKey(u.Id)).Select(u => u.Id).ToList();
        if (gone.Count > 0)
            return ([], "affected unit(s) not in the merged tree: " + string.Join(", ", gone));
        var ids = was.Concat(now).Select(u => u.Id).ToHashSet(StringComparer.Ordinal);
        var selected = after.Where(u => ids.Contains(u.Id)).ToList();
        var hollow = selected.Where(u => LostItsScript(u, was, files)).Select(u => u.Id).ToList();
        if (hollow.Count > 0)
            return ([], "affected unit(s) left with only their harness, their script being gone: " + string.Join(", ", hollow));
        var impure = was.Concat(selected).Where(u => !u.Pure).Select(u => u.Id).Distinct(StringComparer.Ordinal).ToList();
        return impure.Count > 0 ? ([], "affected unit(s) not pure: " + string.Join(", ", impure)) : (selected, null);
    }

    /// <summary>A unit whose merged definition covers only its harness and tests/units.toml, where main's covered a path that is gone:
    /// what is left can have the key of a record that never ran the script.</summary>
    private static bool LostItsScript(ProofUnit merged, IReadOnlyList<ProofUnit> was, Dictionary<string, ProofFile> files) =>
        merged.Paths.All(merged.Common.Contains) && was.Any(u => u.Id == merged.Id && u.Paths.Any(p => !files.ContainsKey(p)));

    /// <summary>Why one changed path cannot be answered by unit records, or null when it can. A unit key holds a file's content and its
    /// executable bit but not its kind, so a change of kind would be answered by the record of the old one.</summary>
    private static string? Unselectable(string path, HashSet<string> known, Dictionary<string, ProofFile> baseFiles, Dictionary<string, ProofFile> files)
    {
        if (files.TryGetValue(path, out var now) && (now.Mode == SymlinkMode || baseFiles.TryGetValue(path, out var was) && was.Mode != now.Mode))
            return $"{path} is a symlink or changed mode";
        return known.Contains(path) ? null : $"{path} is covered by no unit and not declared unchecked";
    }
}
