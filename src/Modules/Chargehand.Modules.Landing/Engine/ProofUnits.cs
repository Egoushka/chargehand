using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Chargehand.Kernel;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>One blob of a committed tree: its git mode and blob id.</summary>
internal sealed record ProofFile(string Mode, string Sha);

/// <summary>One selected check unit: its id, command, covered paths, and whether it is pure enough for the proof gate.</summary>
internal sealed record ProofUnit(string Id, string Run, IReadOnlyList<string> Paths, bool Git, bool Pure);

/// <summary>The unit selector and key contract of tcache/2, ported from <c>bin/tcache.py</c> so the landing service does not depend
/// on a workspace checkout. Auto covers, purity and keys must match the prover byte for byte: a divergence is a miss, never a false hit.</summary>
internal static partial class ProofUnits
{
    public const string UnitsPath = "tests/units.toml";

    private static readonly string[] JsExt = [".mjs", ".cjs", ".js", ".ts", ".tsx", ".jsx", ".mts", ".cts"];
    private static readonly string[] ScriptExt = [".py", ".sh", ".bash", .. JsExt];

    private static readonly Regex TokenRe = new(@"[A-Za-z0-9_@.+~/-]{2,}", RegexOptions.CultureInvariant);
    private static readonly Regex VariableRe = new(@"\$(?:\{[^}\n]*\}|[A-Za-z_]\w*)", RegexOptions.CultureInvariant);
    private static readonly Regex ImportRe = new(@"^\s*(?:from\s+([A-Za-z_]\w*)\s+import|import\s+([A-Za-z_]\w*))", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex JsImportRe = new(@"(?:\bfrom\s*|\bimport\s*\(?\s*|\(\s*)(?:""([^""\n]+)""|'([^'\n]+)'|`([^`\n$]+)`)", RegexOptions.CultureInvariant);
    private static readonly Regex HeredocRe = new(@"<<(?!<)", RegexOptions.CultureInvariant);
    private static readonly Regex NonNewlineRe = new(@"[^\n]", RegexOptions.CultureInvariant);
    private static readonly Regex RunnerGoRe = new(@"^ARG GO\d+=(\d+)\.(\d+)\.\d+\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex GoDirectiveRe = new(@"^go\s+(\d+)\.(\d+)", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private const string CmdPos = @"(?m)^(?:[^#\n]*?(?:[;&|(]|\$\())?\s*(?:\w+=\S*\s+)*";
    private static readonly Regex DockerDaemonRe = new(CmdPos + @"docker\s+(?:run|exec|build|buildx|pull|create)\b", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex CliFetchRe = new(CmdPos + @"(?:uv\s+run\b[^\n;&|]*?--with\b|uvx\s|uv\s+tool\s+run\b|pip3?\s+install\s)", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Dictionary<string, Regex> FetchCmd = new()
    {
        ["go.mod"] = new(CmdPos + @"go\s+(?:test|build|vet|run|install|mod|get|generate)\b", RegexOptions.Multiline | RegexOptions.CultureInvariant),
        ["package.json"] = new(CmdPos + @"(?:npm|npx|pnpm|yarn)\s+\S", RegexOptions.Multiline | RegexOptions.CultureInvariant),
        ["requirements.txt"] = new(CmdPos + @"(?:pip3?|uv)\s+(?:install|pip|run|sync|add)\b", RegexOptions.Multiline | RegexOptions.CultureInvariant),
    };
    private static readonly Dictionary<string, Regex> ManifestDeps = new()
    {
        ["go.mod"] = new(@"^\s*(?:require\s+\S+\s+v\d|[\w.~/-]+\.[\w.~/-]+/\S+\s+v\d)", RegexOptions.Multiline | RegexOptions.CultureInvariant),
        ["package.json"] = new(@"""(?:dependencies|devDependencies)""\s*:\s*\{\s*""", RegexOptions.CultureInvariant),
        ["requirements.txt"] = new(@"^[A-Za-z]", RegexOptions.Multiline | RegexOptions.CultureInvariant),
    };

    public static async Task<Dictionary<string, ProofFile>> ReadTreeAsync(ServiceRepo repo, string rev, CancellationToken ct)
    {
        var r = await GitRunner.RunAsync(repo.Dir, ["ls-tree", "-r", "-z", "--full-tree", rev], ct, utf8Stdout: true);
        if (r.ExitCode != 0)
            throw new InvalidOperationException($"git ls-tree failed: {r.Stderr.Trim()}");
        var files = new Dictionary<string, ProofFile>(StringComparer.Ordinal);
        foreach (var ent in r.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = ent.IndexOf('\t');
            if (tab < 0)
                continue;
            var meta = ent[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (meta.Length < 3 || meta[1] != "blob")
                continue;
            files[ent[(tab + 1)..]] = new ProofFile(meta[0], meta[2]);
        }
        return files;
    }

    public static bool GateEnabled(ProofToml doc)
    {
        foreach (var key in doc.Proof.Keys)
            if (key is not ("gate" or "unchecked"))
                throw new FormatException($"tests/units.toml: unknown [proof] key {key}");
        return ProofToml.Bool(doc.Proof, "gate", false);
    }

    public static IReadOnlyList<ProofUnit> LoadUnits(Dictionary<string, ProofFile> files, Func<string, string> cat, ProofToml doc)
    {
        var ctx = new Ctx(files, cat);
        var units = new List<ProofUnit>();
        var keep = new List<HashSet<string>>();
        AddUnits(doc, files, cat, ctx, units, keep);
        AddUnitSets(doc, files, cat, ctx, units, keep);
        ApplyNarrowPaths(doc, files, units, keep);
        ApplyExtraPaths(doc, files, units);
        ApplyImpure(doc, units);
        var duplicate = units.GroupBy(u => u.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new FormatException($"tests/units.toml: duplicate unit id {duplicate.Key}");
        return units;
    }

    private static void AddUnits(ProofToml doc, Dictionary<string, ProofFile> files, Func<string, string> cat, Ctx ctx,
        List<ProofUnit> units, List<HashSet<string>> keep)
    {
        foreach (var u in doc.Units)
            units.Add(ParseUnit(u, files, cat, ctx, keep));
    }

    private static ProofUnit ParseUnit(Dictionary<string, object> row, Dictionary<string, ProofFile> files, Func<string, string> cat, Ctx ctx,
        List<HashSet<string>> keep)
    {
        RequireKeys(row, "unit", "id", "run", "file", "covers", "harness", "git", "pure");
        var id = ProofToml.String(row, "id");
        var run = ProofToml.String(row, "run");
        var file = row.ContainsKey("file") ? ProofToml.String(row, "file") : null;
        var covers = CoversSpec(row, "covers", defaultAuto: false);
        var paths = covers.Auto
            ? AutoCovers(file ?? throw new FormatException("a unit with covers = auto needs a file"), files, cat, ctx)
            : Expand(covers.Globs, files);
        var protectedPaths = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(file))
        {
            paths.Add(file);
            protectedPaths.Add(file);
        }
        AddCommon(paths, protectedPaths, row, files);
        keep.Add(protectedPaths);
        var pure = ProofToml.HasBool(row, "pure")
            ? ProofToml.Bool(row, "pure", true)
            : !FetchesDependencies(run + "\n" + (file is not null && files.ContainsKey(file) ? cat(file) : ""), paths, cat, files);
        return new ProofUnit(id, run, Sorted(paths), ProofToml.Bool(row, "git", false), pure);
    }

    private static void AddUnitSets(ProofToml doc, Dictionary<string, ProofFile> files, Func<string, string> cat, Ctx ctx,
        List<ProofUnit> units, List<HashSet<string>> keep)
    {
        foreach (var s in doc.UnitSets)
            AddUnitSet(s, files, cat, ctx, units, keep);
    }

    private static void AddUnitSet(Dictionary<string, object> s, Dictionary<string, ProofFile> files, Func<string, string> cat, Ctx ctx,
        List<ProofUnit> units, List<HashSet<string>> keep)
    {
        RequireKeys(s, "unit-set", "glob", "run", "prefix", "covers", "text_match", "text_nomatch", "harness", "git", "pure");
        var rx = GlobRegex(ProofToml.String(s, "glob"));
        var matches = files.Keys.Where(p => rx.IsMatch(p)).OrderBy(p => p, Utf8Comparer.Instance).ToList();
        var (textMatch, textNoMatch) = TextFilters(s);
        var covers = CoversSpec(s, "covers", defaultAuto: true);
        var prefix = s.ContainsKey("prefix") ? ProofToml.String(s, "prefix") : "";
        var runTemplate = ProofToml.String(s, "run");
        var hasPure = ProofToml.HasBool(s, "pure");
        var pureValue = hasPure && ProofToml.Bool(s, "pure", true);
        var git = ProofToml.Bool(s, "git", false);
        foreach (var f in matches)
        {
            if (!TextAllows(f, cat, textMatch, textNoMatch, out var body))
                continue;
            units.Add(ParseUnitSetMatch(s, f, body, hasPure, pureValue, git, prefix, runTemplate, covers, files, cat, ctx, keep));
        }
    }

    private static (string? Match, string? NoMatch) TextFilters(Dictionary<string, object> row)
    {
        var match = row.ContainsKey("text_match") && ProofToml.String(row, "text_match") is { Length: > 0 } m ? m : null;
        var noMatch = row.ContainsKey("text_nomatch") && ProofToml.String(row, "text_nomatch") is { Length: > 0 } nm ? nm : null;
        return (match, noMatch);
    }

    private static bool TextAllows(string file, Func<string, string> cat, string? match, string? noMatch, out string? body)
    {
        body = null;
        if (match is null && noMatch is null)
            return true;
        body = cat(file);
        if (match is not null && !Regex.IsMatch(body, match, RegexOptions.Multiline | RegexOptions.CultureInvariant))
            return false;
        if (noMatch is not null && Regex.IsMatch(body, noMatch, RegexOptions.Multiline | RegexOptions.CultureInvariant))
            return false;
        return true;
    }

    private static ProofUnit ParseUnitSetMatch(Dictionary<string, object> row, string f, string? body, bool hasPure, bool pureValue, bool git,
        string prefix, string runTemplate, (bool Auto, IReadOnlyList<string> Globs) covers, Dictionary<string, ProofFile> files,
        Func<string, string> cat, Ctx ctx, List<HashSet<string>> keep)
    {
        var stem = SplitExtension(BaseName(f))[0];
        var paths = covers.Auto ? AutoCovers(f, files, cat, ctx) : Expand(covers.Globs, files);
        paths.Add(f);
        var protectedPaths = new HashSet<string>(StringComparer.Ordinal) { f };
        AddCommon(paths, protectedPaths, row, files);
        keep.Add(protectedPaths);
        var run = runTemplate.Replace("{file}", f, StringComparison.Ordinal).Replace("{stem}", stem, StringComparison.Ordinal);
        var pure = hasPure ? pureValue : !FetchesDependencies(run + "\n" + (body ?? cat(f)), paths, cat, files);
        return new ProofUnit(prefix + stem, run, Sorted(paths), git, pure);
    }

    private static void ApplyNarrowPaths(ProofToml doc, Dictionary<string, ProofFile> files, List<ProofUnit> units, List<HashSet<string>> keep)
    {
        var known = units.Select(u => u.Id).ToHashSet(StringComparer.Ordinal);
        static bool IsWild(string s) => s.Any(c => c is '*' or '?' or '[');
        var unknown = doc.Narrow.Keys.Where(k => !IsWild(k) && !known.Contains(k)).Order(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
            throw new FormatException($"tests/units.toml: [narrow] names unknown unit id(s) [{string.Join(", ", unknown.Take(5))}]");
        foreach (var (uid, value) in doc.Narrow)
        {
            var matcher = IsWild(uid)
                ? FnmatchRegex(uid)
                : null;
            var matched = Enumerable.Range(0, units.Count)
                .Where(i => matcher is null ? units[i].Id == uid : matcher.IsMatch(units[i].Id))
                .ToList();
            if (matched.Count == 0)
                throw new FormatException($"tests/units.toml: [narrow] pattern {uid} matches no unit");
            var drop = Expand(ProofToml.Strings(value), files);
            foreach (var i in matched)
            {
                var remove = drop.Where(p => !keep[i].Contains(p)).ToHashSet(StringComparer.Ordinal);
                units[i] = units[i] with { Paths = Sorted(units[i].Paths.Where(p => !remove.Contains(p))) };
            }
        }
    }

    private static Regex FnmatchRegex(string pattern)
    {
        var sb = new StringBuilder(@"\A");
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '*')
                sb.Append(".*");
            else if (c == '?')
                sb.Append('.');
            else if (c == '[')
            {
                var j = i + 1;
                if (j < pattern.Length && pattern[j] is '!' or '^')
                    j++;
                if (j < pattern.Length && pattern[j] == ']')
                    j++;
                while (j < pattern.Length && pattern[j] != ']')
                    j++;
                if (j >= pattern.Length)
                    sb.Append(@"\[");
                else
                {
                    var stuff = pattern[(i + 1)..j].Replace("\\", @"\\", StringComparison.Ordinal);
                    sb.Append('[').Append(stuff.StartsWith('!') ? "^" + stuff[1..] : stuff).Append(']');
                    i = j;
                }
            }
            else
                sb.Append(Regex.Escape(c.ToString()));
        }
        return new Regex(sb.Append(@"\z").ToString(), RegexOptions.CultureInvariant);
    }

    private static void ApplyExtraPaths(ProofToml doc, Dictionary<string, ProofFile> files, List<ProofUnit> units)
    {
        foreach (var (uid, value) in doc.Extra)
        {
            var globs = ProofToml.Strings(value);
            for (var i = 0; i < units.Count; i++)
                if (units[i].Id == uid)
                    units[i] = units[i] with { Paths = Sorted(units[i].Paths.ToHashSet(StringComparer.Ordinal).Concat(Expand(globs, files))) };
        }
    }

    private static void ApplyImpure(ProofToml doc, List<ProofUnit> units)
    {
        var impure = doc.Root.TryGetValue("impure", out var impureValue) ? ProofToml.Strings(impureValue).ToHashSet(StringComparer.Ordinal) : [];
        for (var i = 0; i < units.Count; i++)
            if (impure.Contains(units[i].Id))
                units[i] = units[i] with { Pure = false };
    }

    public static IReadOnlyList<string> Affected(IReadOnlyList<ProofUnit> units, IReadOnlySet<string> changed) =>
        [.. units.Where(u => u.Paths.Any(changed.Contains)).Select(u => u.Id)];

    public static IReadOnlyList<ProofUnit> AffectedUnits(IReadOnlyList<ProofUnit> units, IReadOnlySet<string> changed) =>
        [.. units.Where(u => u.Paths.Any(changed.Contains))];

    public static string UnitKey(ProofUnit unit, Dictionary<string, ProofFile> files, string image, string env)
    {
        CheckLine("unit id", unit.Id);
        if (unit.Run.Length == 0 || unit.Paths.Count == 0)
            throw new FormatException($"unit {unit.Id} needs a run and at least one path");
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var runBytes = Encoding.UTF8.GetBytes(unit.Run);
        var head = $"tcache/2\nunit:{unit.Id}\nrun:{runBytes.Length}:{unit.Run}\ngit:{(unit.Git ? 1 : 0)}\nimage:{image}\nenv:{env}\n";
        sha.AppendData(Encoding.UTF8.GetBytes(head));
        string? prev = null;
        foreach (var p in unit.Paths.OrderBy(p => p, Utf8Comparer.Instance))
        {
            CheckLine("path", p);
            if (p == prev)
                continue;
            prev = p;
            if (!files.TryGetValue(p, out var file))
                throw new FormatException($"tests/units.toml: unit {unit.Id} covers {p}, which is not in the tree");
            sha.AppendData(Encoding.UTF8.GetBytes($"file:{p}\0{file.Sha}\0{(file.Mode == "100755" ? "x" : "-")}\n"));
        }
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    private static void CheckLine(string what, string value)
    {
        if (value.Length == 0 || value.Contains('\n') || value.Contains('\0'))
            throw new FormatException($"{what} is empty or holds a newline or NUL");
    }

    private static void RequireKeys(Dictionary<string, object> row, string table, params string[] allowed)
    {
        var set = allowed.ToHashSet(StringComparer.Ordinal);
        foreach (var key in row.Keys)
            if (!set.Contains(key))
                throw new FormatException($"tests/units.toml: unknown key {key} in [[{table}]]");
    }

    private static (bool Auto, IReadOnlyList<string> Globs) CoversSpec(Dictionary<string, object> row, string key, bool defaultAuto)
    {
        if (!row.TryGetValue(key, out var value))
            return (defaultAuto, []);
        return value switch
        {
            string s when s == "auto" => (true, []),
            List<object> list => (false, ProofToml.Strings(list)),
            _ => throw new FormatException($"{key} is not 'auto' or an array of strings"),
        };
    }

    private static void AddCommon(HashSet<string> paths, HashSet<string> protectedPaths, Dictionary<string, object> row, Dictionary<string, ProofFile> files)
    {
        var harness = Expand(ProofToml.Strings(row, "harness"), files);
        paths.UnionWith(harness);
        protectedPaths.UnionWith(harness);
        if (files.ContainsKey(UnitsPath))
        {
            paths.Add(UnitsPath);
            protectedPaths.Add(UnitsPath);
        }
    }

    private static IReadOnlyList<string> Sorted(IEnumerable<string> paths) => [.. paths.Distinct(StringComparer.Ordinal).OrderBy(p => p, Utf8Comparer.Instance)];

    private static HashSet<string> Expand(IReadOnlyList<string> globs, Dictionary<string, ProofFile> files)
    {
        var got = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in globs)
        {
            if (files.ContainsKey(g))
            {
                got.Add(g);
                continue;
            }
            var pre = g.TrimEnd('/') + "/";
            if (!g.Any(c => c is '*' or '?'))
            {
                foreach (var p in files.Keys)
                    if (p.StartsWith(pre, StringComparison.Ordinal))
                        got.Add(p);
                continue;
            }
            var rx = GlobRegex(g);
            foreach (var p in files.Keys)
                if (rx.IsMatch(p))
                    got.Add(p);
        }
        return got;
    }

    private static Regex GlobRegex(string glob)
    {
        var sb = new StringBuilder(@"\A");
        for (var i = 0; i < glob.Length;)
        {
            if (At(glob, i, "**/"))
            {
                sb.Append("(?:.*/)?");
                i += 3;
            }
            else if (At(glob, i, "**"))
            {
                sb.Append(".*");
                i += 2;
            }
            else if (glob[i] == '*')
            {
                sb.Append("[^/]*");
                i++;
            }
            else if (glob[i] == '?')
            {
                sb.Append("[^/]");
                i++;
            }
            else
            {
                sb.Append(Regex.Escape(glob[i].ToString()));
                i++;
            }
        }
        return new Regex(sb.Append(@"\z").ToString(), RegexOptions.CultureInvariant);
    }

}
