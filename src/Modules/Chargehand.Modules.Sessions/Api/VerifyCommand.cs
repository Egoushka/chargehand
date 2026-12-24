using System.Text.Json;
using Chargehand.Contracts;
using Chargehand.Modules.Gateway.Api;
using Chargehand.Modules.Oversight.Api;

namespace Chargehand.Modules.Sessions.Api;

/// <param name="Source">"request" (the caller named the command), "ci" (read from the repository's own CI workflow), "detected", or "declared" (<c>scripts/check.sh</c>, ADR 0078).</param>
public sealed record VerifyPlan(IReadOnlyList<string> Argv, string Source);

/// <summary>The command that verifies a writing node's change (ADR 0035): the request's, else the repository's own test command.</summary>
public static class VerifyCommand
{
    private const long MaxWorkflowBytes = 500_000;

    /// <summary>A command that provably checks nothing: empty, blank, or a shell no-op such as <c>true</c>, <c>:</c> or a bare <c>echo</c>
    /// (CHARGEHAND-431, CHARGEHAND-258), delegating to the one definition shared with <see cref="Contracts.DrivenRules"/>, which also refuses
    /// it outright for a driven request. A caller that names one is not believed; chargehand works out its own command instead.</summary>
    public static bool IsNoOp(IReadOnlyList<string> argv) => NoOpVerify.IsNoOp(argv);

    /// <summary>Null when the caller named none (or a no-op) and the directory has no recognisable test setup.</summary>
    public static VerifyPlan? Resolve(IReadOnlyList<string>? requested, string directory) =>
        requested is { Count: > 0 } && !IsNoOp(requested) ? new VerifyPlan(requested, "request") : Detect(directory);

    /// <summary>Issue 1305: the profile's changed-tests command with the branch's changed paths appended, so only their tests (and whatever typecheck the command itself runs for them) run;
    /// null without a usable command or with no changed paths, so the caller falls back to <see cref="Resolve"/>'s full command. The full suite still runs in the pull request's CI.</summary>
    public static VerifyPlan? Changed(IReadOnlyList<string>? changedTestsCommand, IReadOnlyList<string> changedPaths) =>
        changedTestsCommand is not { Count: > 0 } || IsNoOp(changedTestsCommand) || changedPaths.Count == 0 ? null : new VerifyPlan([.. changedTestsCommand, .. changedPaths], "changed");

    /// <summary>ADR 0078: the check a repository declares, with nothing detected: the request's (the profile's <c>driven.services.verify</c> is merged into it), then
    /// <c>scripts/check.sh</c>. Null: none, and CI is the only check.</summary>
    public static VerifyPlan? Declared(IReadOnlyList<string>? requested, string directory) =>
        requested is { Count: > 0 } && !IsNoOp(requested) ? new VerifyPlan(requested, "request")
        : File.Exists(Path.Combine(directory, "scripts", "check.sh")) ? new VerifyPlan(CheckScript(directory), "declared") : null;

    private static VerifyPlan? Detect(string dir)
    {
        // A repository's own check script is its real test command (docs/guide/driven.md, "scripts/check.sh"); prefer it
        // over a guessed ecosystem command, the way chargehand's own onboarding (RepositoryDetector.AddScripts) already does.
        if (File.Exists(Path.Combine(dir, "scripts", "check.sh")))
            return new(CheckScript(dir), "detected");
        if (DetectFromCi(dir) is { } ci)
            return new(ci, "ci");
        bool Has(string pattern) => Directory.EnumerateFiles(dir, pattern, SearchOption.TopDirectoryOnly).Any();
        if (Has("*.sln") || Has("*.slnx") || Has("*.csproj"))
            return new(["dotnet", "test"], "detected");
        if (File.Exists(Path.Combine(dir, "package.json")) && HasNpmTest(Path.Combine(dir, "package.json")))
            return new(["npm", "test"], "detected");
        if (File.Exists(Path.Combine(dir, "pytest.ini")) || PyprojectUsesPytest(dir))
            return new(["python3", "-m", "pytest"], "detected");
        if (File.Exists(Path.Combine(dir, "pyproject.toml")) || HasPythonTests(dir))
            return new(["python3", "-m", "unittest"], "detected");
        if (File.Exists(Path.Combine(dir, "Cargo.toml")))
            return new(["cargo", "test"], "detected");
        if (File.Exists(Path.Combine(dir, "go.mod")))
            return new(["go", "test", "./..."], "detected");
        return DetectJvm(dir) is { } jvm ? new(jvm, "detected") : null;
    }

    /// <summary>`scripts/check.sh`, with a Node install step first when the repository has a `package.json` (issue #911): without
    /// one, the first run has no `node_modules`, and a tool the script calls through `npx` (as chargehand's own `check.sh` calls
    /// Biome) finds no local binary and fetches an unrelated same-named package from the registry instead of running the real one.</summary>
    private static string[] CheckScript(string dir)
    {
        var shell = RepositoryDetector.ScriptShell(dir, "scripts/check.sh");
        return RepositoryDetector.NodeInstall(dir) is { } install ? ["sh", "-c", $"{install} && {shell} scripts/check.sh"] : [shell, "scripts/check.sh"];
    }

    /// <summary>check, not test: ktlint and detekt (the lint tools of a JVM/Android build, the session-jdk image has the JDK and
    /// Gradle for, ADR 0048) bind their verification tasks to Gradle's check task by default.</summary>
    private static string[]? DetectJvm(string dir)
    {
        bool Has(string pattern) => Directory.EnumerateFiles(dir, pattern, SearchOption.TopDirectoryOnly).Any();
        if (File.Exists(Path.Combine(dir, "gradlew")))
            return ["./gradlew", "check", "--no-daemon"];
        if (Has("build.gradle") || Has("build.gradle.kts") || Has("settings.gradle") || Has("settings.gradle.kts"))
            return ["gradle", "check", "--no-daemon"];
        if (File.Exists(Path.Combine(dir, "pom.xml")))
            return ["mvn", "-B", "test"];
        return null;
    }

    /// <summary>A step that merges, pushes, releases, deploys or publishes: it names "check" or "test" as easily as a test step does (one that waits for the check runs and
    /// then merges), and the worker running it has network (issue #750).</summary>
    private static readonly string[] PublishingWords = ["gh pr merge", "git push", "gh release", "deploy", "publish", "docker push", "nuget push", "twine upload"];

    /// <summary>The first <c>run:</c> step of <c>.github/workflows/*.yml</c> whose text names a test runner or a check (<see cref="RepositoryReadiness.RunsTests"/>) and
    /// nothing of <see cref="PublishingWords"/>, read as one shell script; null when the repository has no workflow, or none of its steps' commands look like tests.</summary>
    private static string[]? DetectFromCi(string dir)
    {
        var workflows = Path.Combine(dir, ".github", "workflows");
        if (!Directory.Exists(workflows))
            return null;
        var files = Directory.EnumerateFiles(workflows, "*.yml").Concat(Directory.EnumerateFiles(workflows, "*.yaml")).Order(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (new FileInfo(file).Length > MaxWorkflowBytes)
                continue;
            foreach (var run in RunSteps(File.ReadAllLines(file)))
                if (RepositoryReadiness.RunsTests([run]) && !PublishingWords.Any(w => run.Contains(w, StringComparison.OrdinalIgnoreCase)))
                    return ["sh", "-c", BuildsItself(run)];
        }
        return null;
    }

    /// <summary>The step without <c>--no-build</c> and <c>--no-restore</c>: in the workflow an earlier step restored and built, here the step runs alone in a fresh container, where
    /// <c>dotnet test --no-build</c> finds no test projects and fails a good branch.</summary>
    private static string BuildsItself(string run) =>
        run.Replace(" --no-build", "", StringComparison.Ordinal).Replace(" --no-restore", "", StringComparison.Ordinal);

    /// <summary>The body of every <c>run:</c> step of a workflow file (<c>- run:</c> or under <c>- name:</c>): a single line as is; a <c>|</c> block as the script it is, its lines kept (a loop, a conditional,
    /// a comment or a continuation is not a command list, issue #750) under <c>set -e</c>, as the forge's own shell stops at the first failing line; a <c>&gt;</c> block folded
    /// into one line, as YAML reads it.</summary>
    private static IEnumerable<string> RunSteps(string[] lines)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            var indented = lines[i].TrimStart();
            if (indented.StartsWith("- ", StringComparison.Ordinal))
                indented = indented[2..].TrimStart();
            if (!indented.StartsWith("run:", StringComparison.Ordinal))
                continue;
            var rest = indented["run:".Length..].Trim();
            if (rest.Length > 0 && rest is not "|" and not ">" and not "|-" and not ">-")
            {
                yield return rest;
                continue;
            }
            var (block, next) = ReadBlock(lines, i + 1);
            if (block.Count > 0)
                yield return rest.StartsWith('>') ? string.Join(' ', block) : "set -e\n" + string.Join('\n', block);
            i = next - 1;
        }
    }

    /// <summary>The indented lines right after a <c>run: |</c>/<c>run: &gt;</c> header, the block's own indentation taken off and the rest kept, and the index of the first line after them.</summary>
    private static (List<string> Lines, int Next) ReadBlock(string[] lines, int start)
    {
        List<string> block = [];
        int? indent = null;
        var i = start;
        for (; i < lines.Length; i++)
        {
            if (lines[i].Trim().Length == 0)
                continue;
            var own = lines[i].Length - lines[i].TrimStart().Length;
            indent ??= own;
            if (own < indent)
                break;
            block.Add(lines[i][indent.Value..].TrimEnd());
        }
        return (block, i);
    }

    private static bool HasNpmTest(string packageJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(packageJson));
            return doc.RootElement.TryGetProperty("scripts", out var scripts) && scripts.TryGetProperty("test", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool PyprojectUsesPytest(string dir) =>
        File.Exists(Path.Combine(dir, "pyproject.toml")) && File.ReadAllText(Path.Combine(dir, "pyproject.toml")).Contains("[tool.pytest", StringComparison.Ordinal);

    private static bool HasPythonTests(string dir) =>
        Directory.Exists(Path.Combine(dir, "tests")) && Directory.EnumerateFiles(Path.Combine(dir, "tests"), "*.py", SearchOption.AllDirectories).Any();

    /// <summary>Changed paths that decide whether the verification means anything: tests, build files, scripts, workflows and the
    /// verification command's own entry point. The worker may edit them; the artifact lists them so a reader can see it.</summary>
    public static IReadOnlyList<string> VerificationPaths(IReadOnlyList<string> changed, VerifyPlan? plan) =>
        [.. changed.Where(p => IsVerificationPath(p, plan))];

    private static bool IsVerificationPath(string path, VerifyPlan? plan)
    {
        var name = Path.GetFileName(path);
        var segments = path.Split('/');
        return segments[..^1].Any(s => s is "test" or "tests" or "scripts" or ".github" or "__tests__")
            || name.Contains("test", StringComparison.OrdinalIgnoreCase) || name.Contains("spec", StringComparison.OrdinalIgnoreCase)
            || name is "Makefile" or "package.json" or "pyproject.toml" or "Cargo.toml" or "go.mod" or "pytest.ini" or "Directory.Build.props"
                or "pom.xml" or "gradlew" or "build.gradle" or "build.gradle.kts" or "settings.gradle" or "settings.gradle.kts"
            || name.EndsWith(".csproj", StringComparison.Ordinal) || name.EndsWith(".sln", StringComparison.Ordinal) || name.EndsWith(".slnx", StringComparison.Ordinal)
            || (plan is not null && plan.Argv.Count > 0 && (plan.Argv[0] == path || plan.Argv[0] == "./" + path));
    }
}
