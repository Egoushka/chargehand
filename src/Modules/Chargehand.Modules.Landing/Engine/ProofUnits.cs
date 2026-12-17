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
internal static class ProofUnits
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
            if (key != "gate")
                throw new FormatException($"tests/units.toml: unknown [proof] key {key}");
        return ProofToml.Bool(doc.Proof, "gate", false);
    }

    public static IReadOnlyList<ProofUnit> LoadUnits(Dictionary<string, ProofFile> files, Func<string, string> cat, ProofToml doc)
    {
        var ctx = new Ctx(files, cat);
        var units = new List<ProofUnit>();
        foreach (var u in doc.Units)
        {
            RequireKeys(u, "unit", "id", "run", "file", "covers", "harness", "git", "pure");
            var id = ProofToml.String(u, "id");
            var run = ProofToml.String(u, "run");
            var file = u.ContainsKey("file") ? ProofToml.String(u, "file") : null;
            var covers = CoversSpec(u, "covers", defaultAuto: false);
            var paths = covers.Auto
                ? AutoCovers(file ?? throw new FormatException("a unit with covers = auto needs a file"), files, cat, ctx)
                : Expand(covers.Globs, files);
            if (!string.IsNullOrEmpty(file))
                paths.Add(file);
            AddCommon(paths, u, files);
            var pure = ProofToml.HasBool(u, "pure")
                ? ProofToml.Bool(u, "pure", true)
                : !FetchesDependencies(run + "\n" + (file is not null && files.ContainsKey(file) ? cat(file) : ""), paths, cat, files);
            units.Add(new ProofUnit(id, run, Sorted(paths), ProofToml.Bool(u, "git", false), pure));
        }
        foreach (var s in doc.UnitSets)
        {
            RequireKeys(s, "unit-set", "glob", "run", "prefix", "covers", "text_match", "text_nomatch", "harness", "git", "pure");
            var rx = GlobRegex(ProofToml.String(s, "glob"));
            var matches = files.Keys.Where(p => rx.IsMatch(p)).OrderBy(p => p, Utf8Comparer.Instance).ToList();
            var textMatch = s.ContainsKey("text_match") && ProofToml.String(s, "text_match") is { Length: > 0 } match ? match : null;
            var textNoMatch = s.ContainsKey("text_nomatch") && ProofToml.String(s, "text_nomatch") is { Length: > 0 } noMatch ? noMatch : null;
            var covers = CoversSpec(s, "covers", defaultAuto: true);
            var prefix = s.ContainsKey("prefix") ? ProofToml.String(s, "prefix") : "";
            var runTemplate = ProofToml.String(s, "run");
            var hasPure = ProofToml.HasBool(s, "pure");
            var pureValue = hasPure && ProofToml.Bool(s, "pure", true);
            var git = ProofToml.Bool(s, "git", false);
            foreach (var f in matches)
            {
                string? body = null;
                if (textMatch is not null || textNoMatch is not null)
                {
                    body = cat(f);
                    if (textMatch is not null && !Regex.IsMatch(body, textMatch, RegexOptions.Multiline | RegexOptions.CultureInvariant))
                        continue;
                    if (textNoMatch is not null && Regex.IsMatch(body, textNoMatch, RegexOptions.Multiline | RegexOptions.CultureInvariant))
                        continue;
                }
                var stem = SplitExtension(BaseName(f))[0];
                var paths = covers.Auto ? AutoCovers(f, files, cat, ctx) : Expand(covers.Globs, files);
                paths.Add(f);
                AddCommon(paths, s, files);
                var run = runTemplate.Replace("{file}", f, StringComparison.Ordinal).Replace("{stem}", stem, StringComparison.Ordinal);
                var pure = hasPure
                    ? pureValue
                    : !FetchesDependencies(run + "\n" + (body ?? cat(f)), paths, cat, files);
                units.Add(new ProofUnit(prefix + stem, run, Sorted(paths), git, pure));
            }
        }
        foreach (var (uid, value) in doc.Extra)
        {
            var globs = ProofToml.Strings(value);
            for (var i = 0; i < units.Count; i++)
                if (units[i].Id == uid)
                    units[i] = units[i] with { Paths = Sorted(units[i].Paths.ToHashSet(StringComparer.Ordinal).Concat(Expand(globs, files))) };
        }
        var impure = doc.Root.TryGetValue("impure", out var impureValue) ? ProofToml.Strings(impureValue).ToHashSet(StringComparer.Ordinal) : [];
        for (var i = 0; i < units.Count; i++)
            if (impure.Contains(units[i].Id))
                units[i] = units[i] with { Pure = false };
        var duplicate = units.GroupBy(u => u.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new FormatException($"tests/units.toml: duplicate unit id {duplicate.Key}");
        return units;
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

    private static void AddCommon(HashSet<string> paths, Dictionary<string, object> row, Dictionary<string, ProofFile> files)
    {
        paths.UnionWith(Expand(ProofToml.Strings(row, "harness"), files));
        if (files.ContainsKey(UnitsPath))
            paths.Add(UnitsPath);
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

    private sealed class Ctx
    {
        private readonly Dictionary<string, ProofFile> _files;
        private readonly Func<string, string> _cat;
        private readonly Dictionary<string, List<string>> _idx = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (HashSet<string> Direct, HashSet<string> Bulk)> _named = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _pkgs = new(StringComparer.Ordinal);
        private bool _pkgsLoaded;

        public Ctx(Dictionary<string, ProofFile> files, Func<string, string> cat)
        {
            _files = files;
            _cat = cat;
            Dirs = [];
            foreach (var p in files.Keys)
            {
                var segments = p.Split('/');
                for (var i = 1; i < segments.Length; i++)
                    Dirs.Add(string.Join('/', segments.Take(segments.Length - i)));
            }
        }

        public HashSet<string> Dirs { get; }

        public List<string> Under(string dir)
        {
            if (!_idx.TryGetValue(dir, out var list))
            {
                var pre = dir + "/";
                _idx[dir] = list = [.. _files.Keys.Where(p => p.StartsWith(pre, StringComparison.Ordinal))];
            }
            return list;
        }

        public (HashSet<string> Direct, HashSet<string> Bulk) Names(string path)
        {
            if (_named.TryGetValue(path, out var cached))
                return cached;
            if (!_pkgsLoaded)
            {
                _pkgsLoaded = true;
                foreach (var f in _files.Keys.OrderBy(p => p, Utf8Comparer.Instance))
                {
                    if (BaseName(f) != "package.json" || f.Contains("node_modules/", StringComparison.Ordinal) || DirName(f).Length == 0)
                        continue;
                    try
                    {
                        using var doc = JsonDocument.Parse(_cat(f));
                        if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && name.GetString() is { Length: > 0 } n)
                            _pkgs[n] = DirName(f);
                    }
                    catch (JsonException)
                    {
                        // Not a package manifest we can read.
                    }
                }
            }
            var result = NamedPaths(path, _cat(path), _files.Keys.ToHashSet(StringComparer.Ordinal), Dirs, Under, _pkgs);
            _named[path] = result;
            return result;
        }
    }

    private static (HashSet<string> Direct, HashSet<string> Bulk) NamedPaths(string path, string text, HashSet<string> files, HashSet<string> dirs,
        Func<string, List<string>> under, Dictionary<string, string> pkgs)
    {
        var baseDir = DirName(path);
        var found = new HashSet<string>(StringComparer.Ordinal);
        var dirHit = new HashSet<string>(StringComparer.Ordinal);
        var code = StripComments(path, text);
        var codeToks = TokenRe.Matches(VariableRe.Replace(code, "")).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        var tokens = TokenRe.Matches(VariableRe.Replace(text, "")).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var tok in tokens)
        {
            var t = tok.TrimEnd('.', ',', ':', ';');
            if (t.Length == 0 || !t.Any(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                continue;
            if (t.StartsWith("./", StringComparison.Ordinal))
                t = t[2..];
            var alts = new List<string> { t };
            var slash = t.TrimStart('/');
            var punct = t.TrimStart('.', ',', ':', ';', '/');
            if (slash.Length > 0 && slash != t)
                alts.Add(slash);
            if (punct.Length > 0 && punct != t && !alts.Contains(punct, StringComparer.Ordinal))
                alts.Add(punct);
            foreach (var candidateToken in alts.Distinct(StringComparer.Ordinal))
            {
                var cands = baseDir.Length > 0 ? new[] { candidateToken, NormPath(Join(baseDir, candidateToken)) } : [candidateToken];
                var matched = false;
                foreach (var cand in cands)
                {
                    if (files.Contains(cand))
                    {
                        if (codeToks.Contains(tok))
                            found.Add(cand);
                        else
                            dirHit.Add(cand);
                        matched = true;
                        break;
                    }
                    var d = cand.TrimEnd('/');
                    if (dirs.Contains(d) && codeToks.Contains(tok) && (tok.EndsWith('/') || d.Contains('/')))
                    {
                        foreach (var p in under(d))
                            dirHit.Add(p);
                        matched = true;
                        break;
                    }
                }
                if (matched)
                    break;
            }
        }
        if (path.EndsWith(".py", StringComparison.Ordinal))
        {
            foreach (Match m in ImportRe.Matches(text))
            {
                var mod = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                foreach (var cand in new[] { Join(baseDir, mod + ".py"), mod + ".py" })
                    if (files.Contains(cand))
                        found.Add(cand);
            }
        }
        if (JsExt.Any(e => path.EndsWith(e, StringComparison.Ordinal)))
        {
            foreach (Match m in JsImportRe.Matches(code))
            {
                var spec = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                if (!spec.StartsWith('.'))
                {
                    var pkg = pkgs.Keys.FirstOrDefault(n => spec == n || spec.StartsWith(n + "/", StringComparison.Ordinal));
                    if (pkg is not null)
                        foreach (var p in under(pkgs[pkg]))
                            dirHit.Add(p);
                    continue;
                }
                var stem = NormPath(Join(baseDir, spec));
                var bases = new List<string> { stem };
                foreach (var e in JsExt)
                    if (stem.EndsWith(e, StringComparison.Ordinal))
                        bases.Add(stem[..^e.Length]);
                foreach (var b in bases)
                {
                    var cands = new List<string> { b };
                    foreach (var e in JsExt.Concat([".json"]))
                        cands.Add(b + e);
                    foreach (var e in JsExt)
                        cands.Add(b + "/index" + e);
                    foreach (var cand in cands)
                        if (files.Contains(cand))
                            found.Add(cand);
                }
            }
        }
        dirHit.ExceptWith(found);
        return (found, dirHit);
    }

    private static string StripComments(string path, string text)
    {
        var js = JsExt.Any(e => path.EndsWith(e, StringComparison.Ordinal));
        var py = path.EndsWith(".py", StringComparison.Ordinal);
        var sh = path.EndsWith(".sh", StringComparison.Ordinal) || path.EndsWith(".bash", StringComparison.Ordinal);
        if (!(js || py || sh) || (sh && (HeredocRe.IsMatch(text) || text.Contains("$'", StringComparison.Ordinal))))
            return text;
        var output = new StringBuilder(text.Length);
        var i = 0;
        var n = text.Length;
        string? q = null;
        var tpl = new List<int>();
        while (i < n)
        {
            var c = text[i];
            if (q is not null)
            {
                if (q.Length == 3)
                {
                    if (At(text, i, q))
                    {
                        output.Append(q);
                        i += 3;
                        q = null;
                        continue;
                    }
                }
                else if (c == q[0])
                {
                    q = null;
                }
                else if (c == '\\' && (q != "'" || js || py))
                {
                    output.Append(text.AsSpan(i, Math.Min(2, n - i)));
                    i += 2;
                    continue;
                }
                else if (c == '\n' && (js || py) && q != "`")
                {
                    q = null;
                }
                else if (js && q == "`" && At(text, i, "${"))
                {
                    output.Append("${");
                    i += 2;
                    tpl.Add(0);
                    q = null;
                    continue;
                }
                output.Append(c);
                i++;
                continue;
            }
            var prev = i > 0 ? text[i - 1] : '\n';
            if (c == '\\' && !js)
            {
                output.Append(text.AsSpan(i, Math.Min(2, n - i)));
                i += 2;
                continue;
            }
            if (js && tpl.Count > 0 && (c == '{' || c == '}'))
            {
                if (c == '{')
                    tpl[^1]++;
                else if (tpl[^1] == 0)
                {
                    tpl.RemoveAt(tpl.Count - 1);
                    q = "`";
                }
                else
                    tpl[^1]--;
                output.Append(c);
                i++;
                continue;
            }
            if (js && c == '/')
            {
                if ((At(text, i, "//") || At(text, i, "/*")) &&
                    (i == 0 || " \t\n;{}(),".Contains(prev)))
                {
                    int j;
                    if (text[i + 1] == '/')
                    {
                        j = text.IndexOf('\n', i);
                        if (j < 0)
                            j = n;
                    }
                    else
                    {
                        j = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                        j = j < 0 ? n : j + 2;
                    }
                    output.Append(NonNewlineRe.Replace(text[i..j], " "));
                    i = j;
                    continue;
                }
                var lineStart = i == 0 ? 0 : text.LastIndexOf('\n', i - 1) + 1;
                var before = text[lineStart..i].TrimEnd();
                if (before.Length == 0 || "=(,:[!&|?{};+-*%<>~^".Contains(before[^1]) || before.EndsWith("return", StringComparison.Ordinal))
                {
                    var j = i + 1;
                    var cls = false;
                    while (j < n && text[j] != '\n')
                    {
                        if (text[j] == '\\')
                        {
                            j += 2;
                            continue;
                        }
                        if (text[j] == '[')
                            cls = true;
                        else if (text[j] == ']')
                            cls = false;
                        else if (text[j] == '/' && !cls)
                            break;
                        j++;
                    }
                    if (j < n && text[j] == '/')
                    {
                        output.Append(text.AsSpan(i, j + 1 - i));
                        i = j + 1;
                        continue;
                    }
                }
            }
            if (!js && c == '#' && (py || " \t\n;|&(".Contains(prev)) &&
                !(prev == ' ' && i > 1 && text[i - 2] == '\\'))
            {
                var j = text.IndexOf('\n', i);
                if (j < 0)
                    j = n;
                output.Append(' ', j - i);
                i = j;
                continue;
            }
            if ((c is '\'' or '"' or '`') && (c != '`' || js))
            {
                q = py && At(text, i, new string(c, 3)) ? new string(c, 3) : c.ToString();
                output.Append(q);
                i += q.Length;
                continue;
            }
            output.Append(c);
            i++;
        }
        return q is not null || tpl.Count > 0 ? text : output.ToString();
    }

    private static HashSet<string> AutoCovers(string unitFile, Dictionary<string, ProofFile> files, Func<string, string> cat, Ctx ctx)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { unitFile };
        var followed = new HashSet<string>(StringComparer.Ordinal) { unitFile };
        var todo = new Stack<string>();
        todo.Push(unitFile);
        while (todo.Count > 0)
        {
            var p = todo.Pop();
            if (!ScriptExt.Any(e => p.EndsWith(e, StringComparison.Ordinal)))
                continue;
            var (direct, bulk) = ctx.Names(p);
            seen.UnionWith(direct);
            seen.UnionWith(bulk);
            foreach (var q in direct.OrderBy(q => q, StringComparer.Ordinal))
                if (followed.Add(q))
                    todo.Push(q);
        }
        return seen;
    }

    private static bool FetchesDependencies(string unitText, HashSet<string> paths, Func<string, string> cat, Dictionary<string, ProofFile> files)
    {
        if (DockerDaemonRe.IsMatch(unitText) || CliFetchRe.IsMatch(unitText))
            return true;
        if (FetchCmd["go.mod"].IsMatch(unitText) && NeedsNewerGo(paths, cat, files))
            return true;
        var named = TokenRe.Matches(unitText).Select(m => m.Value).Where(t => t.Trim('/').Contains('/'))
            .Select(t => t.TrimEnd('/')).ToHashSet(StringComparer.Ordinal);
        foreach (var (name, cmd) in FetchCmd)
        {
            if (!cmd.IsMatch(unitText))
                continue;
            foreach (var p in paths)
            {
                var d = DirName(p);
                var near = d.Length == 0 || named.Any(n => d == n || d.StartsWith(n + "/", StringComparison.Ordinal) || n.StartsWith(d + "/", StringComparison.Ordinal) || n == p);
                if (BaseName(p) == name && near && ManifestDeps[name].IsMatch(cat(p)))
                    return true;
            }
        }
        return false;
    }

    private static bool NeedsNewerGo(HashSet<string> paths, Func<string, string> cat, Dictionary<string, ProofFile> files)
    {
        (int Major, int Minor)? max = null;
        foreach (var p in files.Keys)
        {
            if (!p.EndsWith("/runner/Dockerfile", StringComparison.Ordinal))
                continue;
            foreach (Match m in RunnerGoRe.Matches(cat(p)))
            {
                var val = (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
                if (max is null || val.CompareTo(max.Value) > 0)
                    max = val;
            }
        }
        if (max is null)
            return false;
        foreach (var p in paths)
        {
            if (BaseName(p) != "go.mod")
                continue;
            var m = GoDirectiveRe.Match(cat(p));
            if (m.Success)
            {
                var val = (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
                if (val.CompareTo(max.Value) > 0)
                    return true;
            }
        }
        return false;
    }

    private static string[] SplitExtension(string name)
    {
        var dot = name.LastIndexOf('.');
        if (dot <= 0)
            return [name, ""];
        return [name[..dot], name[dot..]];
    }

    private static string BaseName(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }

    private static string DirName(string path)
    {
        var slash = path.LastIndexOf('/');
        if (slash < 0)
            return "";
        return slash == 0 ? "/" : path[..slash];
    }

    private static bool At(string text, int at, string value) =>
        at >= 0 && at + value.Length <= text.Length && string.CompareOrdinal(text, at, value, 0, value.Length) == 0;

    private static string Join(string a, string b) => a.Length == 0 || b.StartsWith('/') ? b : a.EndsWith('/') ? a + b : a + "/" + b;

    private static string NormPath(string path)
    {
        var absolute = path.StartsWith('/');
        var parts = new List<string>();
        foreach (var seg in path.Split('/'))
        {
            if (seg.Length == 0 || seg == ".")
                continue;
            if (seg == "..")
            {
                if (parts.Count > 0 && parts[^1] != "..")
                    parts.RemoveAt(parts.Count - 1);
                else if (!absolute)
                    parts.Add("..");
            }
            else
                parts.Add(seg);
        }
        var joined = string.Join('/', parts);
        return absolute ? "/" + joined : joined.Length == 0 ? "." : joined;
    }

    private sealed class Utf8Comparer : IComparer<string>
    {
        public static readonly Utf8Comparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y))
                return 0;
            if (x is null)
                return -1;
            if (y is null)
                return 1;
            return Encoding.UTF8.GetBytes(x).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(y));
        }
    }

    /// <summary>Reads committed blobs through one long-lived <c>git cat-file --batch</c>.</summary>
    internal sealed class BlobReader : IDisposable
    {
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);

        private readonly Process _process;
        private readonly Stream _input;
        private readonly Stream _output;
        private readonly Dictionary<string, byte[]> _cache = new(StringComparer.Ordinal);

        public BlobReader(ServiceRepo repo)
        {
            var psi = new ProcessStartInfo("git")
            {
                WorkingDirectory = repo.Dir,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("cat-file");
            psi.ArgumentList.Add("--batch");
            _process = Process.Start(psi) ?? throw new InvalidOperationException("could not start git cat-file");
            _input = _process.StandardInput.BaseStream;
            _output = _process.StandardOutput.BaseStream;
            _ = _process.StandardError.ReadToEndAsync(CancellationToken.None);
        }

        public string Text(string sha) => Encoding.UTF8.GetString(Bytes(sha));

        public string TextStrict(string sha) => StrictUtf8.GetString(Bytes(sha));

        public byte[] Bytes(string sha)
        {
            if (_cache.TryGetValue(sha, out var cached))
                return cached;
            var req = Encoding.UTF8.GetBytes(sha + "\n");
            _input.Write(req);
            _input.Flush();
            var header = Encoding.UTF8.GetString(ReadLine()).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (header.Length < 3 || header[1] != "blob" || !int.TryParse(header[2], NumberStyles.None, CultureInfo.InvariantCulture, out var size))
                throw new InvalidOperationException($"git cat-file: no blob {sha}");
            var data = new byte[size];
            var offset = 0;
            while (offset < data.Length)
            {
                var read = _output.Read(data, offset, data.Length - offset);
                if (read == 0)
                    throw new EndOfStreamException("git cat-file closed its output");
                offset += read;
            }
            if (ReadByte() != '\n')
                throw new InvalidOperationException("git cat-file: malformed response");
            _cache[sha] = data;
            return data;
        }

        private int ReadByte()
        {
            var one = new byte[1];
            return _output.Read(one, 0, 1) == 0 ? -1 : one[0];
        }

        private byte[] ReadLine()
        {
            var line = new List<byte>();
            while (true)
            {
                var b = ReadByte();
                if (b < 0)
                    throw new EndOfStreamException("git cat-file closed its output");
                if (b == '\n')
                    return [.. line];
                line.Add((byte)b);
            }
        }

        public void Dispose()
        {
            try
            {
                _input.Close();
            }
            catch (IOException)
            {
                // Already closed.
            }
            try
            {
                if (!_process.WaitForExit(1000))
                    _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Exited already.
            }
            _process.Dispose();
        }
    }
}
