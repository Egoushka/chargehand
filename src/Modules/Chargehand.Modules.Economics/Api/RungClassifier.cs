using System.Text.RegularExpressions;

namespace Chargehand.Modules.Economics.Api;

/// <summary>The class a task's words name, and the free task it may go to first: the opening word of the title, the first line or the subject, else a build verb, else a read-only phrase (the models policy's route words).</summary>
public sealed record RungClassed(string Class, string Why, string? FreeTask);

/// <summary>What the policy says of one class.</summary>
public sealed record RungClassInfo(IReadOnlyList<string> Chain, string FreeTask, bool FreeFirst, bool Tagged, bool Read);

/// <summary>Words to class, from <see cref="RungData"/>; nothing in it is fixed here, the policy file is the one copy.</summary>
public static partial class RungClassifier
{
    public const string FallthroughWhy = "default class";

    [GeneratedRegex(@"^(subject|spec|branch|repo|pr|commit|range|diff)\s*:\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Header();

    [GeneratedRegex(@"^[\s#>*_`\-\d.)\[\]x]*([A-Za-z]+)")]
    private static partial Regex VerbOf();

    public static RungClassInfo? Info(RungData d, string cls) =>
        d.Classes.TryGetValue(cls, out var c)
            ? new(c.Chain ?? [], c.FreeTask ?? "", FreeFirstFor(d, cls, c), c.Tag is not null, cls == d.Route.ReadOnlyClass)
            : null;

    private static bool FreeFirstFor(RungData d, string cls, RungClass c)
    {
        if (c.Tag is not null)
            return c.FreeFirst;
        if (d.FreeFirst == false)
            return false;
        return d.ClassFreeFirst.TryGetValue(cls, out var own) ? own : c.FreeFirst;
    }

    public static RungClassed Classify(RungData d, string? title, string brief)
    {
        var lines = brief.Split('\n').Select(l => l.Trim()).ToList();
        var first = lines.FirstOrDefault(l => l.Length > 0 && !Header().IsMatch(l));
        var subject = lines.Select(l => Header().Match(l)).FirstOrDefault(m => m.Success && m.Groups[1].Value.Equals("subject", StringComparison.OrdinalIgnoreCase))?.Groups[2].Value.Trim();
        var heads = new[] { title ?? "", first ?? "", subject ?? "" }.Where(h => h.Length > 0).ToList();
        return Opening(d, heads) ?? Words(d, brief);
    }

    private static RungClassed Done(RungData d, string cls, string why)
    {
        var c = d.Classes[cls];
        return c.FreeFirst && !string.IsNullOrEmpty(c.FreeTask) && FreeFirstFor(d, cls, c) ? new(cls, why, c.FreeTask) : new(cls, why, null);
    }

    private static RungClassed? Opening(RungData d, List<string> heads)
    {
        foreach (var name in Order(d))
        {
            var c = d.Classes[name];
            foreach (var p in (c.Tag is { } tag ? [tag] : Enumerable.Empty<string>()).Concat(c.Prefixes ?? []))
            {
                var rx = new Regex($"^[\\s#>*_`-]*{Regex.Escape(p)}[*_`]*\\s*(\\([^)]*\\))?\\s*:", RegexOptions.IgnoreCase);
                if (heads.Any(rx.IsMatch))
                    return Done(d, name, $"opens with {p}:");
            }
        }
        return null;
    }

    private static RungClassed Words(RungData d, string brief)
    {
        var verbs = (d.Route.BuildVerbs ?? []).ToHashSet(StringComparer.Ordinal);
        var verb = Regex.Split(brief, @"[.;!?\n]+").Select(x => VerbOf().Match(x) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null).FirstOrDefault(w => w is not null && verbs.Contains(w));
        var low = brief.ToLowerInvariant();
        var ro = (d.Route.ReadOnly ?? []).FirstOrDefault(low.Contains);
        if (verb is not null && ro is not null)
            return new(d.Route.DefaultClass, $"build verb \"{verb}\" and read-only phrase \"{ro}\": paid", null);
        if (verb is not null)
            return Done(d, d.Route.DefaultClass, $"build verb \"{verb}\"");
        return ro is not null ? Done(d, d.Route.ReadOnlyClass, $"read-only brief (\"{ro}\")") : Done(d, d.Route.DefaultClass, FallthroughWhy);
    }

    /// <summary>Tagged (earned) classes first, then the policy's own order; a class the policy lists but does not define is skipped.</summary>
    private static IEnumerable<string> Order(RungData d)
    {
        var order = (d.Route.Order ?? [.. d.Classes.Keys]).Where(d.Classes.ContainsKey).ToList();
        return order.OrderBy(n => d.Classes[n].Tag is null ? 1 : 0).ThenBy(order.IndexOf);
    }
}
