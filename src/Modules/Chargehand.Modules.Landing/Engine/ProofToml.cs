using System.Globalization;
using System.Text;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>The parsed shape of <c>tests/units.toml</c> that the selector understands. Only the keys tcache reads are accepted, so a
/// file using a newer rule cannot silently be given the old meaning: any unknown shape is a parse error and the landing falls back
/// to its checks.</summary>
internal sealed class ProofToml
{
    private ProofToml()
    {
    }

    public Dictionary<string, object> Root { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, object> Proof { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, object> Extra { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, object> Narrow { get; } = new(StringComparer.Ordinal);

    /// <summary>Workflow metadata tables ([workflow.dropped], [workflow.retire_blocked]) the selector does not read.</summary>
    public Dictionary<string, Dictionary<string, object>> Workflow { get; } = new(StringComparer.Ordinal);
    public List<Dictionary<string, object>> Units { get; } = [];
    public List<Dictionary<string, object>> UnitSets { get; } = [];

    public static ProofToml Parse(string text)
    {
        var parser = new Parser(text);
        var doc = new ProofToml();
        var state = new ParseState(doc);
        while (parser.SkipBlank())
        {
            if (parser.Peek() == '[')
                ReadHeader(parser, state);
            else
                ReadKeyValue(parser, state);
        }
        return doc;
    }

    private static void ReadHeader(Parser parser, ParseState state)
    {
        var array = parser.StartsWith("[[");
        var close = parser.IndexOf(array ? "]]" : "]");
        if (close < 0)
            throw parser.Error("a table header has no closing bracket");
        var name = parser.Slice(parser.Position + (array ? 2 : 1), close).Trim();
        parser.Advance(close + (array ? 2 : 1) - parser.Position);
        parser.EndOfLine();
        state.Open(array, name, parser);
    }

    private static void ReadKeyValue(Parser parser, ParseState state)
    {
        var key = parser.ReadKey();
        var value = parser.ReadValue();
        parser.EndOfLine();
        if (state.Current is null)
        {
            if (key != "impure")
                throw parser.Error($"unknown top-level key {key}");
            if (!state.Doc.Root.TryAdd(key, value))
                throw parser.Error($"duplicate key {key}");
            return;
        }
        if (!state.Current.TryAdd(key, value))
            throw parser.Error($"duplicate key {key} in [{state.Target}]");
        if (state.Target.StartsWith("workflow.", StringComparison.Ordinal) && value is not string)
            throw parser.Error($"{key} in [{state.Target}] is not a string");
    }

    private sealed class ParseState(ProofToml doc)
    {
        private bool _seenProof;
        private bool _seenExtra;
        private bool _seenNarrow;
        private readonly HashSet<string> _seenWorkflow = [];

        public ProofToml Doc { get; } = doc;

        public Dictionary<string, object>? Current { get; private set; }

        public string Target { get; private set; } = "";

        public void Open(bool array, string name, Parser parser)
        {
            switch (array, name)
            {
                case (true, "unit"):
                    Current = [];
                    Doc.Units.Add(Current);
                    Target = "unit";
                    break;
                case (true, "unit-set"):
                    Current = [];
                    Doc.UnitSets.Add(Current);
                    Target = "unit-set";
                    break;
                case (false, "proof") when !_seenProof:
                    _seenProof = true;
                    Current = Doc.Proof;
                    Target = "proof";
                    break;
                case (false, "extra") when !_seenExtra:
                    _seenExtra = true;
                    Current = Doc.Extra;
                    Target = "extra";
                    break;
                case (false, "narrow") when !_seenNarrow:
                    _seenNarrow = true;
                    Current = Doc.Narrow;
                    Target = "narrow";
                    break;
                case (false, var table) when (table is "workflow.dropped" or "workflow.retire_blocked") && _seenWorkflow.Add(table):
                    Current = Doc.Workflow[table] = new Dictionary<string, object>(StringComparer.Ordinal);
                    Target = table;
                    break;
                default:
                    throw parser.Error($"unknown or repeated table [{name}]");
            }
        }
    }

    public static string String(Dictionary<string, object> row, string key, string? fallback = null)
    {
        if (!row.TryGetValue(key, out var value))
            return fallback ?? throw new FormatException($"missing {key}");
        return value as string ?? throw new FormatException($"{key} is not a string");
    }

    public static bool Bool(Dictionary<string, object> row, string key, bool fallback)
    {
        if (!row.TryGetValue(key, out var value))
            return fallback;
        return value is bool flag ? flag : throw new FormatException($"{key} is not a boolean");
    }

    public static bool HasBool(Dictionary<string, object> row, string key) => row.ContainsKey(key);

    public static IReadOnlyList<string> Strings(object? value)
    {
        if (value is List<object> list)
        {
            var outList = new List<string>(list.Count);
            foreach (var item in list)
                outList.Add(item as string ?? throw new FormatException("array element is not a string"));
            return outList;
        }
        throw new FormatException("expected an array of strings");
    }

    public static IReadOnlyList<string> Strings(Dictionary<string, object> row, string key, IReadOnlyList<string>? fallback = null)
    {
        if (!row.TryGetValue(key, out var value))
            return fallback ?? [];
        return Strings(value);
    }

    private sealed class Parser(string text)
    {
        private int _at;

        public int Position => _at;

        public char Peek() => text[_at];

        public bool StartsWith(string value) =>
            _at >= 0 && _at + value.Length <= text.Length && string.CompareOrdinal(text, _at, value, 0, value.Length) == 0;

        public string Slice(int start, int end) => text[start..end];

        public void Advance(int by) => _at += by;

        public int IndexOf(string value)
        {
            var hit = text.IndexOf(value, _at, StringComparison.Ordinal);
            return hit < 0 ? -1 : hit;
        }

        public string ReadKey()
        {
            SkipSpaces();
            string key;
            if (_at < text.Length && text[_at] is '"' or '\'')
            {
                key = ReadString();
            }
            else
            {
                var start = _at;
                while (_at < text.Length && (char.IsAsciiLetterOrDigit(text[_at]) || text[_at] is '_' or '-'))
                    _at++;
                key = text[start.._at];
            }
            if (key.Length == 0)
                throw Error("a key is empty");
            SkipSpaces();
            if (_at >= text.Length || text[_at] != '=')
                throw Error("expected '=' after key");
            _at++;
            return key;
        }

        public object ReadValue()
        {
            SkipSpaces();
            if (_at >= text.Length)
                throw Error("a key has no value");
            switch (text[_at])
            {
                case '"' or '\'':
                    return ReadString();
                case '[':
                    return ReadArray();
                case '{':
                    return ReadInline();
                default:
                    var start = _at;
                    while (_at < text.Length && char.IsAsciiLetter(text[_at]))
                        _at++;
                    var bare = text[start.._at];
                    if (bare == "true")
                        return true;
                    if (bare == "false")
                        return false;
                    throw Error($"unsupported value '{bare}'");
            }
        }

        private List<object> ReadArray()
        {
            var items = new List<object>();
            _at++;
            while (true)
            {
                SkipBlank();
                if (_at >= text.Length)
                    throw Error("an array has no closing bracket");
                if (text[_at] == ']')
                {
                    _at++;
                    return items;
                }
                items.Add(ReadValue());
                SkipBlank();
                if (_at < text.Length && text[_at] == ']')
                {
                    _at++;
                    return items;
                }
                if (_at >= text.Length || text[_at] != ',')
                    throw Error("expected ',' or ']' in an array");
                _at++;
            }
        }

        private Dictionary<string, object> ReadInline()
        {
            var table = new Dictionary<string, object>(StringComparer.Ordinal);
            _at++;
            SkipSpaces();
            if (_at < text.Length && text[_at] == '}')
            {
                _at++;
                return table;
            }
            while (true)
            {
                SkipSpaces();
                if (_at >= text.Length)
                    throw Error("an inline table has no closing brace");
                var key = ReadKey();
                if (!table.TryAdd(key, ReadValue()))
                    throw Error($"duplicate key {key} in an inline table");
                SkipSpaces();
                if (_at < text.Length && text[_at] == '}')
                {
                    _at++;
                    return table;
                }
                if (_at >= text.Length || text[_at] != ',')
                    throw Error("expected ',' or '}' in an inline table");
                _at++;
            }
        }

        private string ReadString()
        {
            var quote = text[_at];
            var multi = StartsWith(new string(quote, 3));
            _at += multi ? 3 : 1;
            if (multi)
                SkipFirstNewline();
            var sb = new StringBuilder();
            while (_at < text.Length)
            {
                if (Closes(quote, multi))
                {
                    _at += multi ? 3 : 1;
                    return sb.ToString();
                }
                if (!multi && text[_at] is '\n' or '\r')
                    break;
                if (text[_at] == '\\' && quote == '"')
                    sb.Append(ReadEscape());
                else
                    sb.Append(text[_at++]);
            }
            throw Error("a string has no closing quote");
        }

        private bool Closes(char quote, bool multi) => multi ? StartsWith(new string(quote, 3)) : text[_at] == quote;

        private void SkipFirstNewline()
        {
            if (_at < text.Length && text[_at] == '\r')
                _at++;
            if (_at < text.Length && text[_at] == '\n')
                _at++;
        }

        private string ReadEscape()
        {
            _at++;
            if (_at >= text.Length)
                throw Error("a string ends in a backslash");
            var c = text[_at++];
            switch (c)
            {
                case 'u' or 'U':
                    return ReadCodePoint(c == 'u' ? 4 : 8);
                case '\n' or '\r':
                    while (_at < text.Length && char.IsWhiteSpace(text[_at]))
                        _at++;
                    return "";
                default:
                    return Simple(c) ?? throw Error($"unknown escape \\{c}");
            }
        }

        private static string? Simple(char c) => c switch
        {
            'n' => "\n",
            't' => "\t",
            'r' => "\r",
            'b' => "\b",
            'f' => "\f",
            '"' => "\"",
            '\\' => "\\",
            _ => null,
        };

        private string ReadCodePoint(int length)
        {
            if (_at + length > text.Length || !int.TryParse(text.AsSpan(_at, length), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                throw Error("a unicode escape is not hex");
            _at += length;
            return char.ConvertFromUtf32(code);
        }

        private void SkipSpaces()
        {
            while (_at < text.Length && text[_at] is ' ' or '\t')
                _at++;
        }

        public bool SkipBlank()
        {
            while (_at < text.Length)
            {
                if (text[_at] == '#')
                    while (_at < text.Length && text[_at] != '\n')
                        _at++;
                else if (char.IsWhiteSpace(text[_at]))
                    _at++;
                else
                    return true;
            }
            return false;
        }

        public void EndOfLine()
        {
            SkipSpaces();
            if (_at < text.Length && text[_at] == '#')
                while (_at < text.Length && text[_at] != '\n')
                    _at++;
            if (_at < text.Length && text[_at] == '\r')
                _at++;
            if (_at < text.Length && text[_at] != '\n')
                throw Error("expected the end of the line");
            if (_at < text.Length)
                _at++;
        }

        public FormatException Error(string message) =>
            new($"tests/units.toml, line {text.AsSpan(0, Math.Min(_at, text.Length)).Count('\n') + 1}: {message}");
    }
}
