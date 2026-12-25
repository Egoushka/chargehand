using System.Globalization;
using System.Text.RegularExpressions;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>Whether a unit fetches dependencies when it runs, which makes it impure. What depends on the tree alone is worked out once per
/// tree, and a pattern runs only on a text that holds one of the words it cannot match without.</summary>
internal static partial class ProofUnits
{
    private const RegexOptions CommandOptions = RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private const string CmdPos = @"(?m)^(?:[^#\n]*?(?:[;&|(]|\$\())?\s*(?:\w+=\S*\s+)*";

    private static readonly Regex RunnerGoRe = new(@"^ARG GO\d+=(\d+)\.(\d+)\.\d+\s*$", CommandOptions);
    private static readonly Regex GoDirectiveRe = new(@"^go\s+(\d+)\.(\d+)", CommandOptions);

    private static readonly Command DockerDaemon = new(["docker"], new(CmdPos + @"docker\s+(?:run|exec|build|buildx|pull|create)\b", CommandOptions));
    private static readonly Command CliFetch = new(["uv", "pip"],
        new(CmdPos + @"(?:uv\s+run\b[^\n;&|]*?--with\b|uvx\s|uv\s+tool\s+run\b|pip3?\s+install\s)", CommandOptions));
    private static readonly Dictionary<string, Command> FetchCmd = new()
    {
        ["go.mod"] = new(["go"], new(CmdPos + @"go\s+(?:test|build|vet|run|install|mod|get|generate)\b", CommandOptions)),
        ["package.json"] = new(["npm", "npx", "yarn"], new(CmdPos + @"(?:npm|npx|pnpm|yarn)\s+\S", CommandOptions)),
        ["requirements.txt"] = new(["pip", "uv"], new(CmdPos + @"(?:pip3?|uv)\s+(?:install|pip|run|sync|add)\b", CommandOptions)),
    };
    private static readonly Dictionary<string, Regex> ManifestDeps = new()
    {
        ["go.mod"] = new(@"^\s*(?:require\s+\S+\s+v\d|[\w.~/-]+\.[\w.~/-]+/\S+\s+v\d)", CommandOptions),
        ["package.json"] = new(@"""(?:dependencies|devDependencies)""\s*:\s*\{\s*""", CommandOptions),
        ["requirements.txt"] = new(@"^[A-Za-z]", CommandOptions),
    };

    private sealed record Command(string[] Words, Regex Pattern)
    {
        public bool In(string text) => Words.Any(w => text.Contains(w, StringComparison.Ordinal)) && Pattern.IsMatch(text);
    }

    private static bool FetchesDependencies(string unitText, HashSet<string> paths, Ctx ctx)
    {
        if (DockerDaemon.In(unitText) || CliFetch.In(unitText))
            return true;
        if (ctx.NewerGoMods.Any(paths.Contains) && FetchCmd["go.mod"].In(unitText))
            return true;
        HashSet<string>? named = null;
        foreach (var (name, cmd) in FetchCmd)
        {
            var covered = ctx.Manifests(name).Where(paths.Contains).ToList();
            if (covered.Count == 0 || !cmd.In(unitText))
                continue;
            named ??= TokenRe.Matches(unitText).Select(m => m.Value).Where(t => t.Trim('/').Contains('/'))
                .Select(t => t.TrimEnd('/')).ToHashSet(StringComparer.Ordinal);
            if (covered.Any(p => Near(p, named)))
                return true;
        }
        return false;
    }

    private static bool Near(string path, HashSet<string> named)
    {
        var d = DirName(path);
        return d.Length == 0 || named.Any(n => d == n || d.StartsWith(n + "/", StringComparison.Ordinal) || n.StartsWith(d + "/", StringComparison.Ordinal) || n == path);
    }

    private sealed partial class Ctx
    {
        private readonly Dictionary<string, List<string>> _manifests = new(StringComparer.Ordinal);
        private List<string>? _newerGoMods;

        /// <summary>The tree's manifests of this name that declare a dependency.</summary>
        public List<string> Manifests(string name)
        {
            if (!_manifests.TryGetValue(name, out var list))
                _manifests[name] = list = [.. _files.Keys.Where(p => BaseName(p) == name && ManifestDeps[name].IsMatch(_cat(p)))];
            return list;
        }

        /// <summary>The <c>go.mod</c> files that ask for a newer Go than any runner image in the tree carries.</summary>
        public List<string> NewerGoMods => _newerGoMods ??= FindNewerGoMods();

        private List<string> FindNewerGoMods()
        {
            var runner = _files.Keys.Where(p => p.EndsWith("/runner/Dockerfile", StringComparison.Ordinal))
                .SelectMany(p => RunnerGoRe.Matches(_cat(p))).Select(Version).ToList();
            if (runner.Count == 0)
                return [];
            var max = runner.Max();
            return [.. _files.Keys.Where(p => BaseName(p) == "go.mod" && GoDirectiveRe.Match(_cat(p)) is { Success: true } m && Version(m).CompareTo(max) > 0)];
        }

        private static (int Major, int Minor) Version(Match m) =>
            (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
    }
}
