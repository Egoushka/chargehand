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

    private static HashSet<string> Dispatchers(ProofToml doc)
    {
        var bare = doc.Dispatchers.Where(e => e.Value is not string why || string.IsNullOrWhiteSpace(why))
            .Select(e => e.Key).Order(StringComparer.Ordinal).ToList();
        if (bare.Count > 0)
            throw new FormatException($"tests/units.toml: [proof] dispatchers needs a reason for {string.Join(", ", bare)}");
        return doc.Dispatchers.Keys.ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>True when what <paramref name="path"/> names is read. A symlink without an extension is: its text names the target.</summary>
    private static bool IsScript(string path, Dictionary<string, ProofFile> files, Func<string, string> cat)
    {
        if (ScriptExt.Any(e => path.EndsWith(e, StringComparison.Ordinal)))
            return true;
        if (BaseName(path).Contains('.', StringComparison.Ordinal) || !files.TryGetValue(path, out var file))
            return false;
        return file.Mode == SymlinkMode || cat(path).StartsWith("#!", StringComparison.Ordinal);
    }

    /// <summary>The extension whose language a script without one is read as; empty when its shebang names none of them.</summary>
    private static string ShebangExtension(string path, string text)
    {
        if (BaseName(path).Contains('.', StringComparison.Ordinal) || !text.StartsWith("#!", StringComparison.Ordinal))
            return "";
        var words = FirstLine(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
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
