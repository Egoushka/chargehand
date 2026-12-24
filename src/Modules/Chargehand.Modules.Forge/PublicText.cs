using System.Text.RegularExpressions;

namespace Chargehand.Modules.Forge;

/// <summary>Text on its way to a code host, where anyone may read it: a home directory of the machine that queued the task becomes <c>~</c>.</summary>
internal static partial class PublicText
{
    public static string Of(string text) => HomeDirectory().Replace(text, "~");

    // A name and a further segment are required, so a web route such as /home/index.html stays; so does a path inside a URL or a repository.
    [GeneratedRegex(@"(?<![\w.~/:-])(?:/(?:home|Users)/[\w.-]+|/root)(?=/)")]
    private static partial Regex HomeDirectory();
}
