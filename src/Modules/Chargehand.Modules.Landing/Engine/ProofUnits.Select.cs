namespace Chargehand.Modules.Landing.Engine;

internal static partial class ProofUnits
{
    private const string SymlinkMode = "120000";

    /// <summary>The units a change needs, selected on both sides. The merged tree alone cannot see a path that is gone, so main's units
    /// select too, and each one is returned as the merged tree defines it, which is what a record has to prove. A non-null
    /// <c>Unresolved</c> says why the change cannot be narrowed to units; the caller then runs the full check.</summary>
    public static (IReadOnlyList<ProofUnit> Units, string? Unresolved) SelectUnits(IReadOnlyList<ProofUnit> before, IReadOnlyList<ProofUnit> after,
        Dictionary<string, ProofFile> baseFiles, Dictionary<string, ProofFile> files, IReadOnlySet<string> changed)
    {
        var unseen = changed.Order(StringComparer.Ordinal).Select(path => Unselectable(path, before, baseFiles, files)).FirstOrDefault(why => why is not null);
        if (unseen is not null)
            return ([], unseen);
        var was = AffectedUnits(before, changed);
        var now = AffectedUnits(after, changed);
        var merged = after.ToDictionary(u => u.Id, StringComparer.Ordinal);
        var gone = was.Where(u => !merged.ContainsKey(u.Id)).Select(u => u.Id).ToList();
        if (gone.Count > 0)
            return ([], "affected unit(s) not in the merged tree: " + string.Join(", ", gone));
        var impure = was.Concat(now).Where(u => !u.Pure).Select(u => u.Id).Distinct(StringComparer.Ordinal).ToList();
        if (impure.Count > 0)
            return ([], "affected unit(s) not pure: " + string.Join(", ", impure));
        var ids = was.Concat(now).Select(u => u.Id).ToHashSet(StringComparer.Ordinal);
        return ([.. after.Where(u => ids.Contains(u.Id))], null);
    }

    /// <summary>Why one changed path cannot be answered by unit records, or null when it can. A unit key holds a file's content and its
    /// executable bit but not its kind, so a change of kind would be answered by the record of the old one.</summary>
    private static string? Unselectable(string path, IReadOnlyList<ProofUnit> before, Dictionary<string, ProofFile> baseFiles,
        Dictionary<string, ProofFile> files)
    {
        if (!files.TryGetValue(path, out var now))
            return before.Any(u => u.Paths.Contains(path, StringComparer.Ordinal)) ? null : $"{path} is not a file in the merged tree and no unit on main covers it";
        var changedKind = baseFiles.TryGetValue(path, out var was) && was.Mode != now.Mode;
        return changedKind || now.Mode == SymlinkMode ? $"{path} is a symlink or changed mode" : null;
    }
}
