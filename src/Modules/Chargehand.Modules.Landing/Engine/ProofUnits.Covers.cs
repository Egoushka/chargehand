using System.Text.Json;

namespace Chargehand.Modules.Landing.Engine;

internal static partial class ProofUnits
{
    private sealed partial class Ctx
    {
        private readonly Dictionary<string, ProofFile> _files;
        private readonly Func<string, string> _cat;
        private readonly Dictionary<string, List<string>> _idx = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (HashSet<string> Direct, HashSet<string> Bulk)> _named = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _pkgs = new(StringComparer.Ordinal);
        private bool _pkgsLoaded;
        private readonly HashSet<string> _paths;
        private readonly Dictionary<string, bool> _scripts = new(StringComparer.Ordinal);
        private readonly ScanCache? _scans;
        private readonly Dictionary<string, HashSet<string>> _globs = new(StringComparer.Ordinal);

        public Ctx(Dictionary<string, ProofFile> files, Func<string, string> cat, IReadOnlySet<string> dispatchers, ScanCache? scans)
        {
            Dispatchers = dispatchers;
            _scans = scans;
            _paths = files.Keys.ToHashSet(StringComparer.Ordinal);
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

        /// <summary><see cref="ProofUnits.Expand"/> over this tree; units share their globs, so each is matched against it once.</summary>
        public HashSet<string> Expand(IReadOnlyList<string> globs)
        {
            var got = new HashSet<string>(StringComparer.Ordinal);
            foreach (var g in globs)
            {
                if (!_globs.TryGetValue(g, out var one))
                    _globs[g] = one = ProofUnits.Expand([g], _files);
                got.UnionWith(one);
            }
            return got;
        }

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

        /// <summary>True when what <paramref name="path"/> names is read. A symlink without an extension is: its text names the target.</summary>
        public bool IsScript(string path)
        {
            if (ScriptExt.Any(e => path.EndsWith(e, StringComparison.Ordinal)))
                return true;
            if (BaseName(path).Contains('.', StringComparison.Ordinal) || !_files.TryGetValue(path, out var file))
                return false;
            if (!_scripts.TryGetValue(path, out var script))
                _scripts[path] = script = file.Mode == SymlinkMode || _cat(path).StartsWith("#!", StringComparison.Ordinal);
            return script;
        }

        /// <summary>A script's parse, taken by blob id from the cache when there is one.</summary>
        private ScriptScan ScanOf(string path)
        {
            var dotted = BaseName(path).Contains('.', StringComparison.Ordinal);
            var kind = KindOf(dotted ? path : path + ShebangExtension(path, _cat(path))); // `bin/tool` in Python is read as `bin/tool.py`
            return _scans is not null && _files.TryGetValue(path, out var file)
                ? _scans.Get(file.Sha, kind, () => Scan(kind, _cat(path)))
                : Scan(kind, _cat(path));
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
            var result = NamedPaths(DirName(path), ScanOf(path), _paths, Dirs, Under, _pkgs);
            _named[path] = result;
            return result;
        }
    }

    private static (HashSet<string> Direct, HashSet<string> Bulk) NamedPaths(string baseDir, ScriptScan scan, HashSet<string> files,
        HashSet<string> dirs, Func<string, List<string>> under, Dictionary<string, string> pkgs)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var dirHit = new HashSet<string>(StringComparer.Ordinal);
        foreach (var token in scan.Tokens)
            foreach (var spelling in token.Spellings)
                if (MatchCandidate(baseDir, token, spelling, files, dirs, under, found, dirHit))
                    break;
        CollectPythonImports(baseDir, scan.PythonModules, files, found);
        CollectJsImports(baseDir, scan.JsSpecs, files, under, pkgs, found, dirHit);
        dirHit.ExceptWith(found);
        return (found, dirHit);
    }

    private static bool MatchCandidate(string baseDir, ScanToken token, string spelling, HashSet<string> files, HashSet<string> dirs,
        Func<string, List<string>> under, HashSet<string> found, HashSet<string> dirHit) =>
        TryCandidate(token, spelling, files, dirs, under, found, dirHit)
        || (baseDir.Length > 0 && TryCandidate(token, NormPath(Join(baseDir, spelling)), files, dirs, under, found, dirHit));

    private static bool TryCandidate(ScanToken token, string cand, HashSet<string> files, HashSet<string> dirs,
        Func<string, List<string>> under, HashSet<string> found, HashSet<string> dirHit)
    {
        if (files.Contains(cand))
        {
            (token.InCode ? found : dirHit).Add(cand);
            return true;
        }
        var d = cand.TrimEnd('/');
        if (!token.InCode || !dirs.Contains(d) || !(token.EndsSlash || d.Contains('/')))
            return false;
        foreach (var p in under(d))
            dirHit.Add(p);
        return true;
    }

    private static void CollectPythonImports(string baseDir, string[] modules, HashSet<string> files, HashSet<string> found)
    {
        foreach (var mod in modules)
            foreach (var cand in new[] { Join(baseDir, mod + ".py"), mod + ".py" })
                if (files.Contains(cand))
                    found.Add(cand);
    }

    private static void CollectJsImports(string baseDir, string[] specs, HashSet<string> files, Func<string, List<string>> under,
        Dictionary<string, string> pkgs, HashSet<string> found, HashSet<string> dirHit)
    {
        foreach (var spec in specs)
        {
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
}
