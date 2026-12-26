using System.Globalization;
using System.Text;

namespace Chargehand.Modules.Gateway.Api;

/// <summary>
/// Reads the <c>[[model]]</c> and <c>[[policy]]</c> rows of a context-policy file into plain dictionaries. Not a general TOML reader:
/// strings (basic, literal, multi-line), arrays, inline tables, and bare values; <c>[model.native]</c> and dotted keys under a row.
/// Any other table is refused, so a typo cannot silently disable a policy. No reflection, so it is Native AOT safe.
/// </summary>
internal sealed class ContextPolicyToml(string text)
{
    private readonly List<Dictionary<string, object>> _models = [];
    private readonly List<Dictionary<string, object>> _policies = [];
    private int _at;

    public static (IReadOnlyList<Dictionary<string, object>> Models, IReadOnlyList<Dictionary<string, object>> Policies) Read(string text)
    {
        var reader = new ContextPolicyToml(text);
        reader.ReadRows();
        return (reader._models, reader._policies);
    }

    private void ReadRows()
    {
        Dictionary<string, object>? target = null;
        while (SkipBlank())
        {
            if (text[_at] == '[')
            {
                target = ReadTableHeader();
                continue;
            }

            if (target is null)
                throw Error("a key belongs inside a [[model]] or [[policy]] table");
            var key = ReadKey();
            var value = ReadValue();
            EndOfLine();
            Assign(target, key, value);
        }
    }

    private Dictionary<string, object> ReadTableHeader()
    {
        var array = _at + 1 < text.Length && text[_at + 1] == '[';
        var close = text.IndexOf(array ? "]]" : "]", _at, StringComparison.Ordinal);
        if (close < 0)
            throw Error("a table header has no closing bracket");
        var name = text[(_at + (array ? 2 : 1))..close].Trim();
        _at = close + (array ? 2 : 1);
        EndOfLine();
        if (array)
            return AddRow(name);
        if (name == "model.native" && _models.Count > 0)
        {
            var native = new Dictionary<string, object>();
            if (!_models[^1].TryAdd("native", native))
                throw Error("a [[model]] row has two [model.native] tables");
            return native;
        }
        throw Error($"unknown table [{name}]");
    }

    private Dictionary<string, object> AddRow(string name)
    {
        var rows = name switch
        {
            "model" => _models,
            "policy" => _policies,
            _ => throw Error($"unknown table [[{name}]]"),
        };
        var row = new Dictionary<string, object>();
        rows.Add(row);
        return row;
    }

    private void Assign(Dictionary<string, object> table, string dotted, object value)
    {
        var parts = dotted.Split('.');
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (!table.TryGetValue(parts[i], out var inner) || inner is not Dictionary<string, object> next)
            {
                next = [];
                table[parts[i]] = next;
            }
            table = next;
        }
        if (!table.TryAdd(parts[^1], value))
            throw Error($"duplicate key '{dotted}'");
    }

    private string ReadKey()
    {
        var equals = text.IndexOf('=', _at);
        var newline = text.IndexOf('\n', _at);
        if (equals < 0 || (newline >= 0 && newline < equals))
            throw Error("expected key = value");
        var key = text[_at..equals].Trim().Trim('"', '\'');
        if (key.Length == 0)
            throw Error("a key is empty");
        _at = equals + 1;
        return key;
    }

    private object ReadValue()
    {
        while (_at < text.Length && text[_at] is ' ' or '\t')
            _at++;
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
                var end = _at;
                while (end < text.Length && text[end] is not ('\n' or '#' or ',' or ']' or '}'))
                    end++;
                var bare = text[_at..end].Trim();
                if (bare.Length == 0)
                    throw Error($"unexpected '{(end < text.Length ? text[end] : ' ')}' where a value belongs");
                _at = end;
                return bare;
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
            if (_at < text.Length && text[_at] == ',')
                _at++;
        }
    }

    private Dictionary<string, object> ReadInline()
    {
        var table = new Dictionary<string, object>();
        _at++;
        while (true)
        {
            SkipBlank();
            if (_at >= text.Length)
                throw Error("an inline table has no closing brace");
            if (text[_at] == '}')
            {
                _at++;
                return table;
            }

            var key = ReadKey();
            Assign(table, key, ReadValue());
            SkipBlank();
            if (_at < text.Length && text[_at] == ',')
                _at++;
        }
    }

    private string ReadString()
    {
        var quote = text[_at];
        var multi = string.CompareOrdinal(text, _at, new string(quote, 3), 0, 3) == 0;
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

            if (text[_at] == '\n' && !multi)
                break;
            if (text[_at] == '\\' && quote == '"')
                sb.Append(ReadEscape());
            else
                sb.Append(text[_at++]);
        }

        throw Error("a string has no closing quote");
    }

    private bool Closes(char quote, bool multi) => multi ? string.CompareOrdinal(text, _at, new string(quote, 3), 0, 3) == 0 : text[_at] == quote;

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

    /// <summary>Skips blanks, newlines and comments; false at the end of the text.</summary>
    private bool SkipBlank()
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

    private void EndOfLine()
    {
        while (_at < text.Length && text[_at] is ' ' or '\t' or '\r')
            _at++;
        if (_at < text.Length && text[_at] == '#')
            while (_at < text.Length && text[_at] != '\n')
                _at++;
        if (_at < text.Length && text[_at] != '\n')
            throw Error("expected the end of the line");
    }

    private FormatException Error(string message) =>
        new($"line {text.AsSpan(0, Math.Min(_at, text.Length)).Count('\n') + 1}: {message}");
}
