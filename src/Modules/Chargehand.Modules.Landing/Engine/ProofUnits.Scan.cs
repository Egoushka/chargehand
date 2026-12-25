using System.Text.RegularExpressions;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>Everything a script's content says before any tree is consulted: a function of the blob and the language it is read as, so it
/// can be kept by blob id. Which of it names a file depends on the tree and is never kept.</summary>
internal static partial class ProofUnits
{
    public enum ScriptKind { Other, Js, Python, Shell }

    /// <summary>One path-like word: the spellings to try, whether it stands outside comments, whether it ends in a slash.</summary>
    public sealed record ScanToken(string[] Spellings, bool InCode, bool EndsSlash);

    public sealed record ScriptScan(ScanToken[] Tokens, string[] PythonModules, string[] JsSpecs)
    {
        /// <summary>About what this parse holds on the heap, objects and characters.</summary>
        public long Bytes { get; } = 96 + Tokens.Sum(t => 64L + t.Spellings.Sum(Weight)) + PythonModules.Sum(Weight) + JsSpecs.Sum(Weight);

        private static long Weight(string s) => 32 + (2L * s.Length);
    }

    /// <summary>Parsed scripts by blob id and kind, at most two <paramref name="budget"/>s of bytes: what a generation did not use is
    /// dropped when the next one fills.</summary>
    public sealed class ScanCache(long budget)
    {
        private readonly Lock _gate = new();
        private Dictionary<(string Blob, ScriptKind Kind), ScriptScan> _current = [];
        private Dictionary<(string Blob, ScriptKind Kind), ScriptScan> _previous = [];
        private long _size;

        public int Count
        {
            get
            {
                lock (_gate)
                    return _current.Count + _previous.Keys.Count(k => !_current.ContainsKey(k));
            }
        }

        public ScriptScan Get(string blob, ScriptKind kind, Func<ScriptScan> parse)
        {
            var key = (blob, kind);
            lock (_gate)
            {
                if (_current.TryGetValue(key, out var hit))
                    return hit;
                if (_previous.TryGetValue(key, out hit))
                    return Keep(key, hit);
            }
            var scan = parse();
            lock (_gate)
                return _current.TryGetValue(key, out var raced) ? raced : Keep(key, scan);
        }

        private ScriptScan Keep((string Blob, ScriptKind Kind) key, ScriptScan scan)
        {
            if (_size + scan.Bytes > budget)
            {
                (_previous, _current) = (_current, []);
                _size = 0;
            }
            _current[key] = scan;
            _size += scan.Bytes;
            return scan;
        }
    }

    /// <summary>The language a name is read as; a script without an extension is passed with its shebang's one appended.</summary>
    private static ScriptKind KindOf(string name)
    {
        if (JsExt.Any(e => name.EndsWith(e, StringComparison.Ordinal)))
            return ScriptKind.Js;
        if (name.EndsWith(".py", StringComparison.Ordinal))
            return ScriptKind.Python;
        return name.EndsWith(".sh", StringComparison.Ordinal) || name.EndsWith(".bash", StringComparison.Ordinal) ? ScriptKind.Shell : ScriptKind.Other;
    }

    private static ScriptScan Scan(ScriptKind kind, string text)
    {
        var code = StripComments(kind, text);
        var codeWords = Matched(TokenRe, VariableRe.Replace(code, ""));
        var words = ReferenceEquals(code, text) ? codeWords : Matched(TokenRe, VariableRe.Replace(text, ""));
        var tokens = new List<ScanToken>(words.Count);
        foreach (var word in words)
        {
            var t = word.TrimEnd('.', ',', ':', ';');
            if (t.Length == 0 || !t.Any(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                continue;
            if (t.StartsWith("./", StringComparison.Ordinal))
                t = t[2..];
            tokens.Add(new ScanToken(TokenAlternatives(t), codeWords.Contains(word), word.EndsWith('/')));
        }
        string[] modules = kind == ScriptKind.Python
            ? [.. ImportRe.Matches(text).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Distinct(StringComparer.Ordinal)]
            : [];
        string[] specs = kind == ScriptKind.Js
            ? [.. JsImportRe.Matches(code).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value)
                .Distinct(StringComparer.Ordinal)]
            : [];
        return new ScriptScan([.. tokens], modules, specs);
    }

    private static HashSet<string> Matched(Regex rx, string text) => rx.Matches(text).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);

    private static string[] TokenAlternatives(string t)
    {
        var alts = new List<string> { t };
        var slash = t.TrimStart('/');
        var punct = t.TrimStart('.', ',', ':', ';', '/');
        if (slash.Length > 0 && slash != t)
            alts.Add(slash);
        if (punct.Length > 0 && punct != t && !alts.Contains(punct, StringComparer.Ordinal))
            alts.Add(punct);
        return [.. alts];
    }

    private static string StripComments(ScriptKind kind, string text)
    {
        if (kind == ScriptKind.Other || (kind == ScriptKind.Shell && (HeredocRe.IsMatch(text) || text.Contains("$'", StringComparison.Ordinal))))
            return text;
        return new CommentStripper(kind == ScriptKind.Js, kind == ScriptKind.Python, text).Run();
    }
}
