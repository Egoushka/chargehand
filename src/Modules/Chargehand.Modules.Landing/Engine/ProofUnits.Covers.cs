using System.Text.Json;
using System.Text.RegularExpressions;

namespace Chargehand.Modules.Landing.Engine;

internal static partial class ProofUnits
{
    private sealed class Ctx
    {
        private readonly Dictionary<string, ProofFile> _files;
        private readonly Func<string, string> _cat;
        private readonly Dictionary<string, List<string>> _idx = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (HashSet<string> Direct, HashSet<string> Bulk)> _named = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _pkgs = new(StringComparer.Ordinal);
        private bool _pkgsLoaded;

        public Ctx(Dictionary<string, ProofFile> files, Func<string, string> cat, IReadOnlySet<string> dispatchers)
        {
            Dispatchers = dispatchers;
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

        public IReadOnlySet<string> Dispatchers { get; }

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
        var lang = path + ShebangExtension(path, text); // the name the language is read from: `bin/tool` in Python is `bin/tool.py`
        var code = StripComments(lang, text);
        var codeToks = TokenRe.Matches(VariableRe.Replace(code, "")).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        var tokens = TokenRe.Matches(VariableRe.Replace(text, "")).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var tok in tokens)
            AddTokenPaths(baseDir, tok, codeToks, files, dirs, under, found, dirHit);
        if (lang.EndsWith(".py", StringComparison.Ordinal))
            CollectPythonImports(baseDir, text, files, found);
        if (JsExt.Any(e => lang.EndsWith(e, StringComparison.Ordinal)))
            CollectJsImports(baseDir, code, files, under, pkgs, found, dirHit);
        dirHit.ExceptWith(found);
        return (found, dirHit);
    }

    private static void AddTokenPaths(string baseDir, string tok, HashSet<string> codeToks, HashSet<string> files, HashSet<string> dirs,
        Func<string, List<string>> under, HashSet<string> found, HashSet<string> dirHit)
    {
        var t = tok.TrimEnd('.', ',', ':', ';');
        if (t.Length == 0 || !t.Any(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            return;
        if (t.StartsWith("./", StringComparison.Ordinal))
            t = t[2..];
        foreach (var candidateToken in TokenAlternatives(t))
        {
            if (MatchCandidate(baseDir, tok, candidateToken, codeToks, files, dirs, under, found, dirHit))
                break;
        }
    }

    private static List<string> TokenAlternatives(string t)
    {
        var alts = new List<string> { t };
        var slash = t.TrimStart('/');
        var punct = t.TrimStart('.', ',', ':', ';', '/');
        if (slash.Length > 0 && slash != t)
            alts.Add(slash);
        if (punct.Length > 0 && punct != t && !alts.Contains(punct, StringComparer.Ordinal))
            alts.Add(punct);
        return [.. alts.Distinct(StringComparer.Ordinal)];
    }

    private static bool MatchCandidate(string baseDir, string tok, string candidateToken, HashSet<string> codeToks, HashSet<string> files,
        HashSet<string> dirs, Func<string, List<string>> under, HashSet<string> found, HashSet<string> dirHit)
    {
        var cands = baseDir.Length > 0 ? new[] { candidateToken, NormPath(Join(baseDir, candidateToken)) } : [candidateToken];
        foreach (var cand in cands)
        {
            if (files.Contains(cand))
            {
                if (codeToks.Contains(tok))
                    found.Add(cand);
                else
                    dirHit.Add(cand);
                return true;
            }
            var d = cand.TrimEnd('/');
            if (dirs.Contains(d) && codeToks.Contains(tok) && (tok.EndsWith('/') || d.Contains('/')))
            {
                foreach (var p in under(d))
                    dirHit.Add(p);
                return true;
            }
        }
        return false;
    }

    private static void CollectPythonImports(string baseDir, string text, HashSet<string> files, HashSet<string> found)
    {
        foreach (Match m in ImportRe.Matches(text))
        {
            var mod = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            foreach (var cand in new[] { Join(baseDir, mod + ".py"), mod + ".py" })
                if (files.Contains(cand))
                    found.Add(cand);
        }
    }

    private static void CollectJsImports(string baseDir, string code, HashSet<string> files, Func<string, List<string>> under,
        Dictionary<string, string> pkgs, HashSet<string> found, HashSet<string> dirHit)
    {
        foreach (Match m in JsImportRe.Matches(code))
        {
            var spec = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            if (!spec.StartsWith('.'))
            {
                AddPackageImport(spec, under, pkgs, dirHit);
                continue;
            }
            AddRelativeImport(baseDir, spec, files, found);
        }
    }

    private static void AddPackageImport(string spec, Func<string, List<string>> under, Dictionary<string, string> pkgs, HashSet<string> dirHit)
    {
        var pkg = pkgs.Keys.FirstOrDefault(n => spec == n || spec.StartsWith(n + "/", StringComparison.Ordinal));
        if (pkg is null)
            return;
        foreach (var p in under(pkgs[pkg]))
            dirHit.Add(p);
    }

    private static void AddRelativeImport(string baseDir, string spec, HashSet<string> files, HashSet<string> found)
    {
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

    private static string StripComments(string path, string text)
    {
        var js = JsExt.Any(e => path.EndsWith(e, StringComparison.Ordinal));
        var py = path.EndsWith(".py", StringComparison.Ordinal);
        var sh = path.EndsWith(".sh", StringComparison.Ordinal) || path.EndsWith(".bash", StringComparison.Ordinal);
        if (!(js || py || sh) || (sh && (HeredocRe.IsMatch(text) || text.Contains("$'", StringComparison.Ordinal))))
            return text;
        return new CommentStripper(js, py, text).Run();
    }

}
