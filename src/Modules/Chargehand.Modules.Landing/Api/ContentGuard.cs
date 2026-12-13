using Chargehand.Kernel;

namespace Chargehand.Modules.Landing.Api;

/// <summary>The scan before anything leaves for a remote (a direct push to a public repository publishes). It is the kernel's <see cref="DiffScan"/>
/// (tokens, private keys, secret file names, literal credentials) plus the repository's own private terms, a case-insensitive substring list. Findings
/// carry a kind and a path, never the matched text.</summary>
public static class ContentGuard
{
    public static IReadOnlyList<ScanFinding> Scan(string diff, IReadOnlyList<string> paths, IReadOnlyList<string> literals, IReadOnlyList<string> terms)
    {
        var findings = new List<ScanFinding>(DiffScan.Scan(diff, literals, paths));
        var live = terms.Where(t => t.Trim().Length > 0).Select(t => t.Trim()).ToList();
        if (live.Count == 0)
            return findings;
        string? path = null;
        foreach (var line in diff.Split('\n'))
        {
            if (line.StartsWith("+++ ", StringComparison.Ordinal))
                path = line.StartsWith("+++ b/", StringComparison.Ordinal) ? line[6..] : null;
            else if (line.StartsWith('+') && live.Any(t => line.Contains(t, StringComparison.OrdinalIgnoreCase)))
                findings.Add(new ScanFinding("private-term", path));
        }
        return [.. findings.Distinct()];
    }
}
