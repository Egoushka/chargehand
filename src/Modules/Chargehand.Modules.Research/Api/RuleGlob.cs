namespace Chargehand.Modules.Research.Api;

/// <summary>
/// A path glob over repository-relative paths with <c>/</c> separators: <c>*</c> and <c>?</c> stay inside one directory name, <c>**</c> crosses
/// directories (<c>**/</c> also matches none), and a pattern without a slash is matched against the whole path, not any directory's.
/// </summary>
internal static class RuleGlob
{
    public static string Normalize(string path)
    {
        var p = path.Replace('\\', '/');
        while (p.StartsWith("./", StringComparison.Ordinal))
            p = p[2..];
        return p.TrimStart('/');
    }

    public static bool Matches(string pattern, string path) => Match(Normalize(pattern).AsSpan(), Normalize(path).AsSpan(), true);

    private static bool Match(ReadOnlySpan<char> pattern, ReadOnlySpan<char> path, bool atStart)
    {
        while (pattern.Length > 0)
        {
            if (pattern.StartsWith("**"))
                return MatchDeep(pattern[2..], path, atStart);
            if (pattern[0] == '*')
                return MatchShallow(pattern[1..], path);
            if (path.Length == 0 || !SameChar(pattern[0], path[0]))
                return false;
            pattern = pattern[1..];
            path = path[1..];
            atStart = false;
        }

        return path.Length == 0;
    }

    private static bool SameChar(char pattern, char path) => pattern == '?' ? path != '/' : pattern == path;

    /// <summary><c>**</c>: any run of characters, directories included; <c>**/</c> must start at a directory boundary.</summary>
    private static bool MatchDeep(ReadOnlySpan<char> rest, ReadOnlySpan<char> path, bool atStart)
    {
        var dirs = rest.StartsWith("/");
        if (dirs)
            rest = rest[1..];
        for (var k = 0; k <= path.Length; k++)
            if ((!dirs || k == 0 && atStart || k > 0 && path[k - 1] == '/') && Match(rest, path[k..], k == 0 && atStart))
                return true;
        return false;
    }

    /// <summary><c>*</c>: any run of characters up to the next <c>/</c>.</summary>
    private static bool MatchShallow(ReadOnlySpan<char> rest, ReadOnlySpan<char> path)
    {
        for (var k = 0; k <= path.Length; k++)
        {
            if (Match(rest, path[k..], false))
                return true;
            if (k < path.Length && path[k] == '/')
                break;
        }

        return false;
    }
}
