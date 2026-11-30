using System.Globalization;
using Chargehand.Config;
using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;

namespace Chargehand.Bench;

/// <summary><c>chargehand bench run &lt;taskset&gt;</c> and <c>chargehand bench report &lt;results.json&gt; [&lt;other.json&gt;]</c> (ADR 0052).</summary>
public static class BenchCli
{
    public const string Usage = """
        usage: chargehand [--profile <path>] bench run <taskset.json> [--dry-run] [--baseline] [--check-pins] [--only <id,id>]
                          [--remote <url template>] [--max-tokens <n>] [--max-usd <n>] [--max-parallel <n>]
                          [--workdir <dir>] [--out <dir>] [--accept-root <dir>] [--url <server>] [--arm chargehand|bare | --arms <arms.json>]
               chargehand bench report <results.json> [<other.json>] [--out <file>]
               chargehand bench publish <results.json> [--out <file>] [--min-tasks <n>]
          run --dry-run   checks the task set, the pins and that every acceptance command exists; starts nothing, calls no model
          run --baseline  runs the repositories' test commands and every acceptance check on the pinned commits in containers: each check must
                          behave as the set says (a change's check fails, an impossible task's guard passes); calls no model
          run             one driven batch per repository on the server (--url, CHARGEHAND_URL; key CHARGEHAND_API_KEY), then the acceptance checks;
                          needs --remote (CHARGEHAND_BENCH_REMOTE) and a cap per batch; writes results.json and report.md to --out
          run --arm bare  the control arm (ADR 0080): each task is one plain agent session on the same pin, goal, model and caps, with none of chargehand's features; the branch it
                          leaves gets the same acceptance check. Run both arms on the same set, then `bench report` the two results files
          run --arms      a bench-arms/v1 file: each arm that the runner builds runs over the same set, one after the other, into <out>/<arm id>; an arm that cannot be built is listed
                          as not built with its reason, never faked. The file needs --max-usd or --max-tokens like any run
          report          renders a results file again, or compares two (the first is the base; a chargehand file and a bare file give the two arms side by side)
          publish         writes the merge rate of a finished replay run as bench-merge-rate/v1 (counts and rates only, for a status page); exit 1 when the run did not
                          finish or graded fewer than --min-tasks tasks (default 20)
        """;

    private static readonly string[] Flags = ["--dry-run", "--baseline", "--check-pins"];
    private static readonly string[] Valued = ["--only", "--remote", "--max-tokens", "--max-usd", "--max-parallel", "--workdir", "--out", "--accept-root", "--url", "--arm", "--arms"];

    public static int Report(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        if (!Parse(args, ["--out"], [], out var positional, out var options, out var problem) || positional.Count is < 1 or > 2)
        {
            error.WriteLine(problem ?? Usage);
            return 2;
        }
        List<BenchResults> loaded = [];
        foreach (var path in positional)
        {
            try
            {
                loaded.Add(BenchResults.Parse(File.ReadAllText(path)) is { Schema: BenchResults.SchemaId } parsed ? parsed : throw new FormatException($"not a {BenchResults.SchemaId} file"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or System.Text.Json.JsonException)
            {
                error.WriteLine($"{path}: {e.Message}");
                return 2;
            }
        }
        var text = loaded.Count == 1 ? BenchReport.Render(loaded[0]) : BenchReport.Compare(loaded[0], loaded[1], Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(positional[0]))) ?? "A", Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(positional[1]))) ?? "B");
        if (options.TryGetValue("--out", out var outFile))
            File.WriteAllText(outFile, text);
        else
            output.Write(text);
        return 0;
    }

    /// <param name="Engines">The container engine, workspace helper and output-volume helper the profile selects (the runner service, or the local Docker CLI); not called for a dry run.</param>
    /// <param name="Server">The HTTP client of the server with its key set; not called for a dry run or a baseline.</param>
    public static async Task<int> RunAsync(IReadOnlyList<string> args, Profile profile, IReadOnlyList<string> presetAllow, AcceptanceLimits limits,
        Func<(IContainerEngine Engine, IWorkspaceEngine Workspace, IOutVolumeEngine Files)> engines, Func<IReadOnlyList<string>, (HttpClient? Client, string? Problem)> server,
        Func<string, string?> env, string workingDirectory, TextWriter output, TextWriter error, CancellationToken ct)
    {
        if (!Parse(args, Valued, Flags, out var positional, out var options, out var problem) || positional.Count != 1)
        {
            error.WriteLine(problem ?? Usage);
            return 2;
        }
        var set = TaskSetLoader.Load(positional[0], out var problems);
        if (set is null || problems.Count > 0)
        {
            foreach (var p in problems)
                error.WriteLine(p);
            return 2;
        }
        long? maxTokens = null;
        decimal? maxUsd = null;
        int? maxParallel = null;
        if ((options.TryGetValue("--max-tokens", out var t) && !TryNumber(t, out maxTokens)) || (options.TryGetValue("--max-usd", out var u) && !TryNumber(u, out maxUsd))
            || (options.TryGetValue("--max-parallel", out var par) && (!TryNumber(par, out maxParallel) || maxParallel is < 1 or > 4)))
        {
            error.WriteLine("--max-tokens and --max-usd need a positive number; --max-parallel 1 to 4.");
            return 2;
        }
        IReadOnlySet<string>? only = options.TryGetValue("--only", out var ids) ? ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal) : null;
        var dryRun = options.ContainsKey("--dry-run");
        var baseline = options.ContainsKey("--baseline");
        var arm = options.GetValueOrDefault("--arm");
        if (arm is not (null or BenchResults.ChargehandArm or BenchResults.BareArm) || (baseline && arm is not null))
        {
            error.WriteLine(baseline ? "--baseline starts no session, so --arm does not apply." : "--arm is chargehand or bare.");
            return 2;
        }
        BenchArmsFile? armsFile = null;
        if (options.TryGetValue("--arms", out var armsPath))
        {
            if (arm is not null || baseline)
            {
                error.WriteLine("--arms replaces --arm and starts sessions, so --baseline does not apply.");
                return 2;
            }
            try
            {
                armsFile = BenchArmsFile.Load(File.ReadAllText(armsPath), (profile.McpServers ?? new Dictionary<string, McpServerSettings>()).Keys.ToHashSet(StringComparer.Ordinal), out var armProblems);
                foreach (var p in armProblems)
                    error.WriteLine($"{armsPath}: {p}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                error.WriteLine($"{armsPath}: {e.Message}");
                return 2;
            }
            if (armsFile is null)
                return 2;
            var driven = armsFile.Arms.Where(a => a.NotBuilt is null && !a.IsBare).Skip(1).FirstOrDefault();
            if (driven is not null)
            {
                error.WriteLine($"arm '{driven.Id}': two chargehand arms cannot be told apart until the runner passes a per-arm model, preset and MCP set; list one.");
                return 2;
            }
        }
        if (dryRun && baseline)
        {
            error.WriteLine("--dry-run and --baseline are two different checks; pick one.");
            return 2;
        }

        var driven = profile.Driven;
        var allow = presetAllow.Concat(driven?.Network?.Allow ?? []).Distinct().ToList();
        string? ImageFor(BenchRepository repo) => driven?.Images is { Count: > 0 } images ? SharedServicesPlan.PickImage(driven.Services, [repo.Ecosystem], images[0]) : null;
        var mode = driven?.Governor?.Mode is { } m ? m.ToString().ToLowerInvariant() : null;
        var environment = new BenchEnvironment(ImageFor, allow, mode, TimeSpan.FromMinutes(15), repo => driven?.Services?.Images?.ContainsKey(repo.Ecosystem) == true);
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var workDirectory = Path.GetFullPath(options.GetValueOrDefault("--workdir") ?? Path.Combine(workingDirectory, "runs", "bench", "work"));
        var outDirectory = Path.GetFullPath(options.GetValueOrDefault("--out") ?? Path.Combine(workingDirectory, "runs", "bench", $"{set.Name}-{stamp}"));
        var bench = new BenchOptions(outDirectory, environment, only, dryRun, baseline, options.ContainsKey("--check-pins"), options.GetValueOrDefault("--remote") ?? env("CHARGEHAND_BENCH_REMOTE"),
            maxTokens, maxUsd, maxParallel, arm == BenchResults.BareArm ? arm : null);
        var workspace = new GitBenchWorkspace(workDirectory, options.GetValueOrDefault("--accept-root"));

        if (dryRun && armsFile is null)
            return await new BenchRunner(workspace, null, null, output).RunAsync(set, bench, ct);
        if (baseline)
        {
            var (engine, helper, files) = engines();
            return await new BenchRunner(workspace, null, new ContainerAcceptanceRunner(engine, helper, files, limits), output).RunAsync(set, bench, ct);
        }

        // Without a file the run is one arm, as before; with one, each buildable arm gets a directory of its own.
        var plan = armsFile is null ? [(Spec: (BenchArmSpec?)null, Options: bench)]
            : armsFile.Arms.Where(a => a.NotBuilt is null).Select(a => (Spec: (BenchArmSpec?)a, Options: bench with { OutDirectory = Path.Combine(outDirectory, a.Id), Arm = a.IsBare ? BenchResults.BareArm : null })).ToList();
        if (armsFile is not null)
        {
            foreach (var skipped in armsFile.Arms.Where(a => a.NotBuilt is not null))
                await output.WriteLineAsync($"arm {skipped.Id}: not built: {skipped.NotBuilt}");
            if (plan.Count == 0)
            {
                error.WriteLine("no arm in the file can be built yet.");
                return 2;
            }
        }
        if (dryRun)
        {
            var code = 0;
            foreach (var (spec, armOptions) in plan)
            {
                if (spec is not null)
                    await output.WriteLineAsync($"arm {spec.Id}:");
                code = Math.Max(code, await new BenchRunner(workspace, null, null, output).RunAsync(set, armOptions, ct));
            }
            return code;
        }

        // The server comes first: a run that cannot reach one should not have started a container engine.
        var (client, serverProblem) = server(options.TryGetValue("--url", out var url) ? ["--url", url] : []);
        if (client is null)
        {
            error.WriteLine(serverProblem);
            return 2;
        }
        using (client)
        {
            var (engine, helper, files) = engines();
            var worst = 0;
            foreach (var (spec, armOptions) in plan)
            {
                if (spec is not null)
                    await output.WriteLineAsync($"arm {spec.Id}:");
                worst = Math.Max(worst, await new BenchRunner(workspace, new BenchServer(client), new ContainerAcceptanceRunner(engine, helper, files, limits), output).RunAsync(set, armOptions, ct));
            }
            return worst;
        }
    }

        // The server comes first: a run that cannot reach one should not have started a container engine.
        var (client, serverProblem) = server(options.TryGetValue("--url", out var url) ? ["--url", url] : []);
        if (client is null)
        {
            error.WriteLine(serverProblem);
            return 2;
        }
        using (client)
        {
            var (engine, helper, files) = engines();
            return await new BenchRunner(workspace, new BenchServer(client), new ContainerAcceptanceRunner(engine, helper, files, limits), output).RunAsync(set, bench, ct);
        }
    }

    private static bool TryNumber<T>(string text, out T? value) where T : struct, IParsable<T>, IComparable<T>
    {
        value = null;
        if (!T.TryParse(text, CultureInfo.InvariantCulture, out var parsed) || parsed.CompareTo(default) <= 0)
            return false;
        value = parsed;
        return true;
    }

    /// <summary>Flags and valued options in any order after the positional arguments.</summary>
    private static bool Parse(IReadOnlyList<string> args, IReadOnlyCollection<string> valued, IReadOnlyCollection<string> flags, out List<string> positional, out Dictionary<string, string> options, out string? problem)
    {
        positional = [];
        options = [];
        problem = null;
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (flags.Contains(a))
                options[a] = "";
            else if (valued.Contains(a))
            {
                if (i + 1 >= args.Count)
                {
                    problem = $"{a} needs a value.\n{Usage}";
                    return false;
                }
                options[a] = args[++i];
            }
            else if (a.StartsWith("--", StringComparison.Ordinal))
            {
                problem = $"unknown option {a}.\n{Usage}";
                return false;
            }
            else
                positional.Add(a);
        }
        return true;
    }
}
