using System.Text.RegularExpressions;

namespace Chargehand.Modules.Runners.Api;

public static partial class ContainerTemplate
{
    /// <summary>The variable Codex reads its state directory from. It is pinned to <see cref="CodexMountPoint"/>: a caller's value is refused unless it is that path.</summary>
    public const string CodexHomeVariable = "CODEX_HOME";

    /// <summary>Where a <c>codex login</c> directory is mounted read-write in the container: a directory, not the one auth file, because Codex replaces the file by rename.</summary>
    public const string CodexMountPoint = "/codex-home";

    /// <summary>Whether <paramref name="path"/> is a host directory the template accepts for a Codex home: absolute, plain segments, no <c>..</c>, no colon, comma or whitespace.</summary>
    public static bool IsCodexHomePath(string path) => CodexHomePathPattern().IsMatch(path);

    /// <summary>The mount and the pinned variable of a Codex home; nothing when the spec has none, so such a line is unchanged.</summary>
    private static string[] CodexMounts(ContainerSpec spec)
    {
        if (spec.CodexHome is not { } host)
        {
            if (spec.Env.ContainsKey(CodexHomeVariable))
                throw new ArgumentException($"{CodexHomeVariable} is set by the template, from the spec's Codex home", nameof(spec));
            return [];
        }
        Check(CodexHomePathPattern(), host, "Codex home (a plain absolute host path)");
        return ["-v", $"{host}:{CodexMountPoint}", "-e", $"{CodexHomeVariable}={CodexMountPoint}"];
    }

    [GeneratedRegex(@"^/(?!\.\.?(/|$))[A-Za-z0-9_.+@-]+(/(?!\.\.?(/|$))[A-Za-z0-9_.+@-]+)*\z")]
    private static partial Regex CodexHomePathPattern();
}
