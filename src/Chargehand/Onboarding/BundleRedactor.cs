using System.Text.RegularExpressions;
using Chargehand.Kernel;

namespace Chargehand.Onboarding;

/// <summary>What <c>chargehand report</c> knows about the machine, so a value it would print can be recognised and replaced.</summary>
/// <param name="Home">The user's home directory.</param>
/// <param name="User">The login name.</param>
/// <param name="Machine">The host name.</param>
/// <param name="Terms">Names the user asked to hide as well (a project, an employer, a repository).</param>
public sealed record RedactionContext(string Home, string User, string Machine, IReadOnlyList<string> Terms);

/// <summary>
/// The text of a support bundle with everything that identifies the person or the machine taken out: secrets by shape,
/// URLs down to their host, absolute paths, e-mail and IP addresses, the user, host and extra terms. The bundle is meant to be
/// pasted into a public issue, so a value is replaced when in doubt.
/// </summary>
public static partial class BundleRedactor
{
    // Words that name a tool or a role, not a person: a host called "node" must not turn "node 22" into "<redacted> 22".
    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
        { "node", "localhost", "root", "user", "admin", "runner", "ubuntu", "debian", "docker", "git", "claude", "opencode", "codex", "chargehand", "dotnet", "build", "work", "test", "dev" };

    private static readonly string[] KeptPathPrefixes = ["/usr/", "/bin/", "/sbin/", "/etc/", "/lib/", "/proc/", "/dev/"];

    public static string Text(string text, RedactionContext context)
    {
        text = PrivateKeyBlock().Replace(text, "[redacted private key]");
        text = Redaction.ScrubShapes(text);
        text = Url().Replace(text, UrlHost);
        text = Email().Replace(text, "<email>");
        text = Replace(text, context.Home.TrimEnd('/', '\\'), "~");
        text = HomeDirectory().Replace(text, "~");
        text = AbsolutePath().Replace(text, m => KeptPathPrefixes.Any(p => m.Value.StartsWith(p, StringComparison.Ordinal)) ? m.Value : "<path>");
        text = WindowsPath().Replace(text, "<path>");
        text = KnownToken().Replace(text, "<token>");
        text = Ipv4().Replace(text, m => m.Value is "127.0.0.1" or "0.0.0.0" ? m.Value : "<ip>");
        text = LongToken().Replace(text, m => IsGitSha(m.Value) || !HasLetterAndDigit(m.Value) ? m.Value : "<token>");
        foreach (var term in context.Terms.Append(context.User).Append(context.Machine))
            text = ReplaceWord(text, term);
        return text;
    }

    private static string UrlHost(Match m)
    {
        var host = m.Groups["host"].Value;
        var shown = host is "localhost" or "127.0.0.1" or "github.com" or "api.github.com" or "api.nuget.org" ? host : "<host>";
        return $"{m.Groups["scheme"].Value}://{shown}{m.Groups["port"].Value}";
    }

    private static string Replace(string text, string value, string with) =>
        value.Length < 2 ? text : text.Replace(value, with, StringComparison.Ordinal);

    private static string ReplaceWord(string text, string term) =>
        term.Length < 3 || CommonWords.Contains(term) ? text : Regex.Replace(text, $@"(?<!\w){Regex.Escape(term)}(?!\w)", "<redacted>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool IsGitSha(string value) => value.Length == 40 && value.All(Uri.IsHexDigit);

    private static bool HasLetterAndDigit(string value) => value.Any(char.IsLetter) && value.Any(char.IsDigit);

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----.*?(?:-----END [A-Z ]*PRIVATE KEY-----|$)", RegexOptions.Singleline)]
    private static partial Regex PrivateKeyBlock();

    [GeneratedRegex(@"(?<scheme>[a-z][a-z0-9+.-]*)://(?:[^/\s@""'<>]+@)?(?<host>\[[0-9a-fA-F:]+\]|[^/\s:""'?#<>]+)(?<port>:\d+)?[^\s""'<>]*", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+")]
    private static partial Regex Email();

    [GeneratedRegex(@"(?:/home|/Users|/root)(?:/[^\s/""'<>:,;)\]}]*)?")]
    private static partial Regex HomeDirectory();

    [GeneratedRegex(@"(?<![\w.~<>/-])/(?:[\w.@+=%~-]+/)+[\w.@+=%~-]*")]
    private static partial Regex AbsolutePath();

    [GeneratedRegex(@"\b[A-Za-z]:\\(?:[^\s\\""'<>|]+\\?)*")]
    private static partial Regex WindowsPath();

    [GeneratedRegex(@"\b(?:(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|glpat-[A-Za-z0-9_-]{16,}|xox[abprs]-[A-Za-z0-9-]{10,}|AKIA[0-9A-Z]{16}|AIza[0-9A-Za-z_-]{30,}|eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]*|npm_[A-Za-z0-9]{30,})")]
    private static partial Regex KnownToken();

    [GeneratedRegex(@"\b(?:\d{1,3}\.){3}\d{1,3}\b")]
    private static partial Regex Ipv4();

    [GeneratedRegex(@"(?<![A-Za-z0-9+/=_-])[A-Za-z0-9+/=_-]{32,}(?![A-Za-z0-9+/=_-])")]
    private static partial Regex LongToken();
}
