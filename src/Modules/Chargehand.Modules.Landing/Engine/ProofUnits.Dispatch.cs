using System.Text.RegularExpressions;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>What <c>covers = "auto"</c> follows: a script by its extension, or by its shebang when it has none, and nothing behind a
/// script that <c>[proof.dispatchers]</c> lists. The list is read from the parsed document, which is main's, never the landing's.</summary>
internal static partial class ProofUnits
{
    /// <summary>How much of a first line Linux reads (BINPRM_BUF_SIZE).</summary>
    private const int ShebangRead = 256;

    private static readonly (string Extension, Regex Name)[] Interpreters =
    [
        (".py", new Regex(@"\A(?:python|pypy)(?:\d+(?:\.\d+)*)?\z", RegexOptions.CultureInvariant)),
        (".js", new Regex(@"\A(?:node|nodejs|bun|deno|tsx|ts-node)\z", RegexOptions.CultureInvariant)),
        (".sh", new Regex(@"\A(?:sh|bash|dash)\z", RegexOptions.CultureInvariant)),
    ];

    private static readonly Regex EnvSplitRe = new(@"\A(?:-[iv0]*S|--split-string=)(.+)", RegexOptions.CultureInvariant);

    /// <summary>The list is a table of its own; as a key under <c>[proof]</c> it would be read by nobody.</summary>
    private static void RejectDispatchersKey(ProofToml doc)
    {
        if (doc.Proof.ContainsKey("dispatchers"))
            throw new FormatException("tests/units.toml: dispatchers is its own table, [proof.dispatchers], not a key under [proof]");
    }

    private static HashSet<string> Dispatchers(ProofToml doc)
    {
        RejectDispatchersKey(doc);
        var bare = doc.Dispatchers.Where(e => e.Value is not string why || string.IsNullOrWhiteSpace(why))
            .Select(e => e.Key).Order(StringComparer.Ordinal).ToList();
        if (bare.Count > 0)
            throw new FormatException($"tests/units.toml: [proof] dispatchers needs a reason for {string.Join(", ", bare)}");
        return doc.Dispatchers.Keys.ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The extension whose language a script without one is read as; empty when its shebang names none of them.</summary>
    private static string ShebangExtension(string path, string text)
    {
        if (BaseName(path).Contains('.', StringComparison.Ordinal) || !text.StartsWith("#!", StringComparison.Ordinal))
            return "";
        var words = Words(FirstLine(text));
        var name = TakeCommand(words);
        if (name == "env")
        {
            SkipEnvArguments(words);
            name = TakeCommand(words);
        }
        if (name == "uv")
            return words.Contains("run") || words.Contains("--script") ? ".py" : "";
        return Interpreters.FirstOrDefault(i => i.Name.IsMatch(name)).Extension ?? "";
    }

    /// <summary>The first line after <c>#!</c>, cut as tcache.py cuts it: by code points, not bytes.</summary>
    private static string FirstLine(string text)
    {
        var end = 0;
        for (var read = 0; read < ShebangRead && end < text.Length && text[end] != '\n'; read++)
            end += char.IsSurrogatePair(text, end) ? 2 : 1;
        return text[2..end];
    }

    /// <summary>Splits as Python's <c>str.split()</c> does, which also counts U+001C to U+001F as white space.</summary>
    private static List<string> Words(string line)
    {
        var words = new List<string>();
        var start = 0;
        for (var i = 0; i <= line.Length; i++)
        {
            if (i < line.Length && !char.IsWhiteSpace(line[i]) && line[i] is not (>= '\u001c' and <= '\u001f'))
                continue;
            if (i > start)
                words.Add(line[start..i]);
            start = i + 1;
        }
        return words;
    }

    private static string TakeCommand(List<string> words)
    {
        if (words.Count == 0)
            return "";
        var name = BaseName(words[0]);
        words.RemoveAt(0);
        return name;
    }

    private static void SkipEnvArguments(List<string> words)
    {
        while (words.Count > 0 && (words[0].StartsWith('-') || words[0].Contains('=', StringComparison.Ordinal)))
        {
            var word = words[0];
            words.RemoveAt(0);
            var joined = EnvSplitRe.Match(word);
            if (joined.Success)
                words.Insert(0, joined.Groups[1].Value);
            else if (word is "-u" or "--unset" or "-C" or "--chdir" && words.Count > 0)
                words.RemoveAt(0);
        }
    }
}
