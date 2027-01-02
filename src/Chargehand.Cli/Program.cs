// chargehand CLI. Exit codes: 0 completed, 1 failed or denied, 2 usage error, 3 needs input.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Chargehand;
using Chargehand.Config;
using Chargehand.Contracts;
using Chargehand.Evals;
using Chargehand.Kernel;
using Chargehand.Mcp;
using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Batches.Api;
using Chargehand.Modules.Conversations.Api;
using Chargehand.Modules.Events.Api;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Modules.Memory.Api;
using Chargehand.Modules.PeerClones.Api;
using Chargehand.Modules.Research.Api;
using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;
using Chargehand.Modules.Warmer.Api;
using Chargehand.Runtimes.Acp.Api;
using Chargehand.Runtimes.ClaudeCode.Api;
using Chargehand.Runtimes.OpenCode.Api;
using Chargehand.Server;
using Chargehand.Verification;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

const string Usage = """
    usage: chargehand [--profile profiles/local.json] <command>
      run                          reads request/v1 on stdin, writes result/v1 on stdout
      serve                        HTTP /v1/runs and MCP /v1/mcp (profile http; 127.0.0.1 by default)
      mcp                          the MCP tool over stdio, for a client that starts chargehand itself
      verify <result.json> --public-key <key.pem>
                                   checks a signed result offline; exit 0 valid, 1 invalid or unsigned, 2 usage
      egress --listen <ip:port> --allow <host,*.suffix,...>
                                   the allowlist proxy of a driven-session batch's egress container (CONNECT to port 443 only)
      runner --listen <ip:port> --images <digest,...> --egress-image <digest>
                                   the service in front of the container engine for driven sessions (key in CHARGEHAND_RUNNER_KEY)
      runs adherence <stream.jsonl>...
                                   whether driven sessions kept to the change skill's steps, from their stored streams
      runs replay <actions.jsonl>  prints a recorded run's tool calls and handover steps in order, read-only (ADR 0090)
      runs kill --all              removes every driven-session container and batch network by label (works with the server down)
      learn report [--since <days>d|<time>] [--include-bench]
      learn replay [--budget-factor <n>] [--stop-signal <signal>]... [--since <days>d|<time>] [--include-bench]
                                   replays the learning log under a candidate governor policy: stops, false stops (stopped tasks that completed), spend after the stop, per signal and size class
      learn phases [--last <runs>]  median wall seconds per run phase (clone, restore, model turns, checks, handover) over the last runs, 30 by default
                                   what finished driven tasks taught, per repository and size class: spend, completion, governor checkpoints,
                                   how their pull requests ended (reads learning.jsonl next to the run log; the server writes it)
      learn publish [--out <file>] the unattended merge rate: { merged, batches, asOf } over every driven task, for an external status page
                                   (not bench publish's replay-benchmark rate); prints to stdout, or writes --out
      cost report --since <time> [--json]  labels every run with issue, pr, task class and outcome (exit 1 on an UNKNOWN); cost per merged issue, free-first route
      cost [--json]                dollars per merged pull request per repository and preset over 7 and 30 days, and the spend that left
                                   nothing (run log joined to the outcomes the server recorded in learning.jsonl)
      stats report --since <time> [--json]  billed dollars, price-table dollars and subscription share per day, model and account, read
                                   straight from the run log's calls
      watch <run-id> [--url <server>]
                                   one line per event of a run on a server until its result; exit 0 completed, 1 failed, 3 needs input
                                   (server: --url or CHARGEHAND_URL, key: CHARGEHAND_API_KEY, else the profile's http block)
      cancel <run-id> [--url <server>]
                                   asks the server to cancel a run
      accounts add <account> [--label <text>] | list | revoke <key-id>
                                   keys of the accounts in the profile's http.accounts; a new key is printed once (ADR 0050)
      show <run-id>                prints a run and its calls from the run log
      why <path>:<line> [--repo <dir>] [--stream <stream.jsonl>]
                                   which run wrote that line (git blame, the commit's Chargehand-* trailers, then the run log's goal and the
                                   batch records' session); with --stream, the session messages that edited the file. Works without a profile
      takeover <batch-run>/<task> [--repo <dir>] [--remote <name>] [--worktree <dir>]
                                   a stalled driven task's pushed branch in a local worktree (<repo>/.claude/worktrees/takeover-<task>) with its
                                   handoff in .chargehand/ (handoff.json, progress.md); prints the claude command that opens a session there
      budget status|ignore <subscription|api> --reason <why>|clear <subscription|api>
                                   the owner's four-hour ignores of the subscription hold and of the API fallback's cap; each is separate
      reconcile <run-id>           reads gateway spend rows (JSONL) on stdin, prints own vs gateway cost
      cache <run-id>               cache report: reads, writes and hit rate per call; the first block that changed
      routes [run-log.jsonl ...]   routing report per preset, node kind and model; suggestions only
      escalations [run-log.jsonl ...]   logprob escalations versus gate failures caught, as JSON
      score <run-id> <0-1> [name]  records a hand score for a run (name defaults to quality)
      eval seed <cell> <run-id>... proposes eval items (JSONL on stdout) from runs in the log, for review
      eval seed-human-fixes <edits.jsonl>
                                   proposes eval items (JSONL on stdout) for review/worker, code/writer and driven/session from issue #452's
                                   classified human-edits store, one per commit whose category names a lesson (CHARGEHAND issue #453)
      eval support <examples.jsonl> runs the support judge over labelled claims and prints agreement and every miss
      eval score-claims <claims.jsonl> --repo <dir> --commit <sha> [--out <verdicts.jsonl>]   resolves each claim's path:line locators at the commit and judges the cited text
      eval push <cell>             pushes reviewed items (JSONL on stdin) to the cell's Langfuse dataset
      eval gate <base> <change> [--cells a,b] [--changed-files f] [--pr-body f] [--name n] [--cells-file f]
                                   [--change-cells-file f] [--allow-uncovered]
                                   paired runs of the base and change prompts/ and presets/; exit 1 when blocked
      eval levers [--levers f] [--cells a,b] [--pass q] [--name n] [--work d]
                                   token-saving levers (evals/levers.json) paired against this checkout over the cells' items:
                                   tokens and pass rate per cell, preset and lever (docs/guide/token-levers.md)
      eval best-of-n [runs.jsonl] [--fixture] [--prices profile.json] [--out file]
                                   pass rate per dollar, best-of-N on free models against single paid runs (runs/best-of-n.jsonl;
                                   example rows marked "fixture" when none exist)
      prompts sync                 pushes prompt blocks to Langfuse prompt management
      extensions check [--preset <name>] [--probe <query>]
                                   connects each mcp_servers entry, checks the memory mappings and the presets' services
                                   against the tools it lists; one line per item, exit 1 on a problem; --probe also runs one recall
      bench run <taskset.json> [--dry-run|--baseline] [--only <ids>] [--remote <template>] [--max-tokens <n>] [--max-usd <n>] [--out <dir>]
                                   measures driven batches on a task set of public repositories: pass rate, honest stops, spend, governor decisions
                                   (--dry-run and --baseline call no model; `chargehand bench run` alone prints its full usage)
      bench replay import|baseline  turns merged pull requests into bench tasks and checks each task's withheld tests (no model; `chargehand bench replay` prints its usage)
      bench report <results.json> [<other.json>]
                                   renders a benchmark's results again, or compares two runs
      bench publish <results.json> [--out <file>] [--min-tasks <n>]
                                   the merge rate of a finished replay run as bench-merge-rate/v1, for the website's live status
      init [<repo path>] [--profile <out path>] [--force]
                                   reads a repository's marker files, prints its ecosystems, the proposed context.verify and the
                                   package hosts the driven egress allowlist lacks, and writes a starter profile (never over a file without --force)
      setup-prompt [<repo path>] [--profile <path>]
                                   prints a markdown setup prompt for your own coding AI to install chargehand, create a profile,
                                   check the setup with doctor and try one read-only request; needs no profile or network
      adopt <owner/repo> [--path <checkout>] [--image <ref>] [--write] [--canary] [--canary-preset <name>] [--url <server>] [--timeout <seconds>]
                                   runs the detected setup, build, test and lint commands in the session image on a copy of the checkout, proposes
                                   driven.services.verify (--write sets it), starts one read-only canary run with --canary, and lists what is missing
      report [--out <file>] [--stdout] [--redact <term>]...
                                   writes a redacted support bundle (versions, doctor, profile, last run's shape) to paste into a bug report; no secrets, home paths or request text
      version                      prints the chargehand version (also --version)
      doctor [--profile <path>]    checks a setup, one ok/warn/fail line per check with the fix; exit 1 when a check fails
      incident <repo path> [--commit <ref>]
                                   reads an alert on stdin (Alertmanager or Grafana webhook JSON, or text) and prints a request/v1 for the incident preset; pipe it to run
      claims check [--root <dir>] [--changed-since <ref>] [--test-list <file>] [--json]
                                   checks that what docs/guide cites (cites markers) still exists; exit 0 clean, 1 a line per finding (no profile)
      release-notes <repo path> --from <tag or commit> [--to <ref>]
                                   prints a request/v1 for the release-notes preset, the range's commits as inputs (git only); pipe it to run
    prompts/ and presets/ come from the current directory when it has both (a checkout), else from the install; the
    run log is the profile's run_log, else runs/run-log.jsonl in a checkout, else a per-user file (README).
    """;

System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
var argv = args.ToList();
// What the issue sweep shares with intake (its GitHub host, heads and state), set by GitHubIntake below; the server composes the sweep from it.
Chargehand.Automation.SweepParts? sweepParts = null;
var profilePath = Environment.GetEnvironmentVariable("CHARGEHAND_PROFILE") ?? "profiles/local.json";
var profileGiven = Environment.GetEnvironmentVariable("CHARGEHAND_PROFILE") is { Length: > 0 };
if (argv.Count >= 2 && argv[0] == "--profile")
{
    profilePath = argv[1];
    profileGiven = true;
    argv.RemoveRange(0, 2);
}
// `bench run <set> --profile <path>` reads like the other verbs' global option.
if (argv is ["bench", ..] && argv.IndexOf("--profile") is var benchProfileAt and >= 0 && benchProfileAt + 1 < argv.Count)
{
    profilePath = argv[benchProfileAt + 1];
    argv.RemoveRange(benchProfileAt, 2);
}
// Offline and profile-free: a verifier holds a result and a public key, nothing else (ADR 0036).
if (argv is ["verify", .. var verifyArgs])
    return Chargehand.Signing.VerifyCli.Run(verifyArgs, Console.Out, Console.Error);
// Reads stored session streams only (ADR 0039).
if (argv is ["runs", "adherence", .. var adherenceArgs])
    return Chargehand.Modules.Sessions.Api.AdherenceCli.Run(adherenceArgs, Console.Out, Console.Error);
// Reads a recorded action log only and changes nothing (ADR 0090).
if (argv is ["runs", "replay", .. var replayArgs])
    return Chargehand.Modules.Journal.Api.ReplayCli.Run(replayArgs, Console.Out, Console.Error);
// A client of a running server: it reads the profile only for what --url and the environment leave out.
if (argv is ["watch" or "cancel", var watchRun, .. var watchOptions])
{
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    var (client, problem) = Chargehand.Modules.Watch.Api.WatchCli.Connect(watchOptions, Environment.GetEnvironmentVariable, ProfileServer);
    if (client is null)
    {
        Console.Error.WriteLine(problem);
        return 2;
    }
    using (client)
        return argv[0] == "watch"
            ? await Chargehand.Modules.Watch.Api.WatchCli.WatchAsync(client, watchRun, Console.Out, Console.Error, stop.Token)
            : await Chargehand.Modules.Watch.Api.WatchCli.CancelAsync(client, watchRun, Console.Out, Console.Error, stop.Token);
}
// Profile-free too: the egress container of a driven-session batch holds an allowlist and nothing else (ADR 0039).
if (argv is ["egress", .. var egressArgs])
{
    using var stop = new CancellationTokenSource();
    using var sigterm = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, _ => stop.Cancel());
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    return await Chargehand.Modules.Gateway.Api.EgressCli.RunAsync(egressArgs, Console.Error, stop.Token);
}
// The runner service holds the container engine's socket so `serve` never has to (ADR 0039); it is profile-free as well.
if (argv is ["runner", .. var runnerArgs])
{
    using var stop = new CancellationTokenSource();
    using var sigterm = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, _ => stop.Cancel());
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    return await Chargehand.Hosts.Runner.RunnerCli.RunAsync(runnerArgs, Console.Error, stop.Token);
}
// The command a driven-session container runs (ADR 0039); not listed in the usage: it is not for a person to type.
if (argv is ["session", .. var sessionArgs])
{
    using var stop = new CancellationTokenSource();
    using var sigterm = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, _ => stop.Cancel());
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    return await Chargehand.Modules.Sessions.Api.SessionCli.RunAsync(sessionArgs, Console.Error, stop.Token);
}
// What a fresh verification container runs (ADR 0039); not for a person to type.
if (argv is ["verify-branch", .. var verifyBranchArgs])
{
    using var stop = new CancellationTokenSource();
    using var sigterm = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, _ => stop.Cancel());
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    return await Chargehand.Hosts.Session.VerifyBranchCli.RunAsync(verifyBranchArgs, Console.Out, Console.Error, stop.Token);
}
// Best-of-N report (docs/specs/2026-11-30-best-of-n.md): a file read and a file written, no profile.
if (argv is ["eval", "best-of-n", .. var bestOfNArgs])
    return Chargehand.Evals.BestOfNCli.Run(bestOfNArgs, Directory.GetCurrentDirectory(), File.Exists(profilePath) ? profilePath : null, Console.Out, Console.Error);
// Benchmarks (ADR 0052): a report is a file read; a run reads the profile for the images, the allowlist and the server it may reach.
if (argv is ["bench", "report", .. var benchReportArgs])
    return Chargehand.Bench.BenchCli.Report(benchReportArgs, Console.Out, Console.Error);
if (argv is ["bench", "publish", .. var benchPublishArgs])
    return Chargehand.Bench.BenchPublish.Run(benchPublishArgs, Console.Out, Console.Error);
if (argv is ["bench", "replay", .. var benchReplayArgs])
{
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    return await Chargehand.Bench.ReplayCli.RunAsync(benchReplayArgs, Console.Out, Console.Error, stop.Token);
}
if (argv is ["bench", "run", .. var benchRunArgs])
{
    Profile benchProfile;
    try
    {
        benchProfile = Profile.Load(profilePath);
    }
    catch (ChargehandException e)
    {
        Console.Error.WriteLine($"{profilePath}: {e.Message}");
        Console.Error.WriteLine(e.Action);
        return 2;
    }
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    return await Chargehand.Bench.BenchCli.RunAsync(benchRunArgs, benchProfile, DrivenPresetAllow(), BenchLimits(), () => BenchEngines(benchProfile),
        connectArgs => Chargehand.Modules.Watch.Api.WatchCli.Connect(connectArgs, Environment.GetEnvironmentVariable, ProfileServer), Environment.GetEnvironmentVariable,
        Directory.GetCurrentDirectory(), Console.Out, Console.Error, stop.Token);
}
if (argv is ["bench", ..])
{
    Console.Error.WriteLine(Chargehand.Bench.BenchCli.Usage);
    return 2;
}
// Profile-free: init writes the profile, and doctor reports one that does not load.
if (argv is ["init", .. var initArgs])
    return Chargehand.Onboarding.InitCli.Run(initArgs, Directory.GetCurrentDirectory(), profilePath, DrivenPresetAllow(), Console.Out, Console.Error);
// Profile-free: it prints instructions for a person's own AI, and reads no profile.
if (argv is ["setup-prompt", .. var setupPromptArgs])
    return Chargehand.Onboarding.SetupPromptCli.Run(setupPromptArgs, Directory.GetCurrentDirectory(), profileGiven ? profilePath : null, Console.Out, Console.Error);
// Profile-free: it maps an alert to a request for `run` (CHARGEHAND-192).
if (argv is ["incident", .. var incidentArgs])
    return await Chargehand.Modules.Intake.Api.IncidentCli.RunAsync(incidentArgs, Directory.GetCurrentDirectory(), Console.In, Console.Out, Console.Error, DateTimeOffset.UtcNow, CancellationToken.None);
// Profile-free: it reads a repository's git log and prints a request for `run` (CHARGEHAND-191).
if (argv is ["release-notes", .. var releaseNotesArgs])
    return await Chargehand.ReleaseNotes.ReleaseNotesCli.RunAsync(releaseNotesArgs, Directory.GetCurrentDirectory(), Console.Out, Console.Error, CancellationToken.None);
// Profile-free: it checks that what docs/guide cites still exists in the working tree (#785).
if (argv is ["claims", .. var claimsArgs])
    return await Chargehand.Automation.ClaimsCli.RunAsync(claimsArgs, Directory.GetCurrentDirectory(), Console.Out, Console.Error, CancellationToken.None);
// Reads git blame and, where it can, the run log (ADR 0074): with no profile or no log it still answers from the commit's trailers.
if (argv is ["why", .. var whyArgs])
{
    var whySetting = Profile.Load(profilePath).RunLog;
    var (_, whyLogPath) = InstallPaths.Resolve(whySetting, Directory.GetCurrentDirectory(), AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify));
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    return await Chargehand.Modules.Tasks.Api.WhyCli.RunAsync(whyArgs, new JsonlRunLog(whyLogPath), Path.Combine(Path.GetDirectoryName(Path.GetFullPath(whyLogPath))!, "records"),
        Directory.GetCurrentDirectory(), Console.Out, Console.Error, stop.Token);
}
// Reads the run log and git only: it needs no server (issue 443).
if (argv is ["takeover", .. var takeoverArgs])
{
    var (_, takeoverLogPath) = InstallPaths.Resolve(Profile.Load(profilePath).RunLog, Directory.GetCurrentDirectory(), AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify));
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    return await Chargehand.Modules.Batches.Api.TakeoverCli.RunAsync(takeoverArgs, new JsonlRunLog(takeoverLogPath), Directory.GetCurrentDirectory(), Console.Out, Console.Error, stop.Token);
}
if (argv is ["adopt", .. var adoptArgs])
{
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    return await Chargehand.Onboarding.AdoptCli.RunAsync(adoptArgs, profilePath, new Chargehand.Onboarding.SystemAdoptHost(),
        connectArgs => Chargehand.Modules.Watch.Api.WatchCli.Connect(connectArgs, Environment.GetEnvironmentVariable, ProfileServer), Console.Out, Console.Error, stop.Token);
}
if (argv is ["version" or "--version" or "-v"])
{
    var versionHost = new Chargehand.Onboarding.SystemReportHost();
    Console.WriteLine(versionHost.ToolCommit is { } commit ? $"chargehand {versionHost.ToolVersion} ({commit})" : $"chargehand {versionHost.ToolVersion}");
    return 0;
}
if (argv is ["report", .. var reportArgs])
{
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    string? reportProfileLog = null;
    try
    {
        reportProfileLog = Profile.Load(profilePath).RunLog;
    }
    catch (ChargehandException)
    {
        // A profile that does not load is what the bundle reports; the run log falls back to the default place.
    }
    var (_, reportRunLog) = InstallPaths.Resolve(reportProfileLog, Directory.GetCurrentDirectory(), AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify));
    return await Chargehand.Onboarding.ReportCli.RunAsync(reportArgs, profilePath, reportRunLog, new Chargehand.Onboarding.SystemDoctorEnvironment(), DrivenPresetAllow(),
        new Chargehand.Onboarding.SystemReportHost(), Directory.GetCurrentDirectory(), TimeProvider.System.GetUtcNow(), Console.Out, Console.Error, stop.Token);
}
if (argv is ["doctor", .. var doctorArgs])
{
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    return await Chargehand.Onboarding.DoctorCli.RunAsync(doctorArgs, profilePath, new Chargehand.Onboarding.SystemDoctorEnvironment(), DrivenPresetAllow(), Console.Out, Console.Error, stop.Token,
        new Chargehand.Onboarding.SystemReportHost());
}
if (argv.Count == 0 || argv[0] is not ("run" or "serve" or "mcp" or "show" or "reconcile" or "cache" or "routes" or "escalations" or "score" or "eval" or "prompts" or "extensions" or "runs" or "accounts" or "learn" or "cost" or "stats" or "budget"))
{
    Console.Error.WriteLine(Usage);
    return 2;
}

Profile profile;
try
{
    profile = Profile.Load(profilePath);
}
catch (ChargehandException e)
{
    Console.Error.WriteLine($"{profilePath}: {e.Message}");
    Console.Error.WriteLine(e.Action);
    return 2;
}
var (root, runLogPath) = InstallPaths.Resolve(profile.RunLog, Directory.GetCurrentDirectory(), AppContext.BaseDirectory,
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify));
var runLog = new JsonlRunLog(runLogPath);
// What finished driven tasks taught (ADR 0045): the server appends to it, `learn report` reads it.
var learning = new Chargehand.Modules.Oversight.Api.JsonlLearningStore(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "learning.jsonl"));
// One pool for memory and services (ADR 0034). Connections open on first use, so a command that uses neither never connects; disposed when the process ends.
await using var mcpPool = new McpConnectionPool(profile.McpServers ?? new Dictionary<string, McpServerSettings>(), profile.Secret);
var services = new ServiceResolver(mcpPool);
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
var ct = cts.Token;

switch (argv)
{
    case ["run"]:
        return await Run();
    case ["serve"]:
        return await Serve();
    case ["mcp"]:
        return await Mcp();
    case ["accounts", .. var accountArgs]:
        return AccountsCli.Run(accountArgs, profile.Http?.Accounts ?? [], AccountsCli.KeysFile(runLogPath), Console.Out, Console.Error);
    case ["show", var id]:
        return await Show(id);
    case ["runs", "kill", "--all"]:
        return await Chargehand.Modules.Runners.Api.RunsCli.KillAllAsync(new Chargehand.Modules.Runners.Api.DockerCliEngine(), Console.Out, Console.Error, ct);
    case ["learn", "phases", .. var phaseOptions]:
        return await Chargehand.Modules.Oversight.Api.LearningCli.PhasesAsync(phaseOptions, learning, Console.Out, Console.Error, ct);
    case ["learn", "replay", .. var replayOptions]:
        return await Chargehand.Modules.Oversight.Api.LearningCli.ReplayAsync(replayOptions, learning, Console.Out, Console.Error, DateTimeOffset.UtcNow, ct);
    case ["learn", "report", .. var learnOptions]:
        return await Chargehand.Modules.Oversight.Api.LearningCli.RunAsync(learnOptions, learning, Console.Out, Console.Error, DateTimeOffset.UtcNow, ct);
    case ["learn", "publish", .. var publishOptions]:
        return await Chargehand.Modules.Oversight.Api.UnattendedMergeRate.RunAsync(publishOptions, learning, Console.Out, Console.Error, DateTimeOffset.UtcNow, ct);
    case ["cost", "report", .. var costReportOptions]:
        return await Chargehand.Modules.Economics.Api.CostLedgerCli.RunAsync(costReportOptions, await runLog.ReadAllAsync(ct),
            new Chargehand.Modules.Economics.Api.RecordedPullRequestStates(await learning.ReadAsync(ct)), Console.Out, Console.Error, DateTimeOffset.UtcNow,
            report => JsonSerializer.Serialize(report, ContractJson.Options), ct);
    case ["cost", .. var costOptions]:
        return await Chargehand.Modules.Economics.Api.CostCli.RunAsync(costOptions, runLog, learning, Console.Out, Console.Error, DateTimeOffset.UtcNow,
            report => JsonSerializer.Serialize(report, ContractJson.Options), ct);
    case ["stats", "report", .. var statsReportOptions]:
        return await Chargehand.Modules.Economics.Api.StatsCli.RunAsync(statsReportOptions, await runLog.ReadAllAsync(ct), Console.Out, Console.Error, DateTimeOffset.UtcNow,
            report => JsonSerializer.Serialize(report, ContractJson.Options), ct);
    case ["budget", .. var budgetArgs]:
        return BudgetCli.Run(budgetArgs, Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, Environment.UserName, TimeProvider.System, Console.Out, Console.Error);
    case ["reconcile", var id]:
        return await Reconcile(id);
    case ["cache", var id]:
        var calls = (await runLog.ReadAsync(id, ct)).Calls;
        Console.Write(CacheReport.Build(calls));
        return calls.Count == 0 ? 1 : 0;
    case ["routes", .. var logs]:
        var data = await Task.WhenAll((logs.Count == 0 ? [runLogPath] : logs).Select(l => new JsonlRunLog(l).ReadAllAsync(ct)));
        Console.Write(RoutingReport.Build(new RunLogData([.. data.SelectMany(d => d.Starts)], [.. data.SelectMany(d => d.Runs)],
            [.. data.SelectMany(d => d.Calls)], [.. data.SelectMany(d => d.Scores)])));
        return 0;
    case ["escalations", .. var escLogs]:
        var escData = await Task.WhenAll((escLogs.Count == 0 ? [runLogPath] : escLogs).Select(l => new JsonlRunLog(l).ReadAllAsync(ct)));
        Console.Write(Chargehand.Modules.Economics.Api.LogprobEscalation.ReportJson(new RunLogData([], [], [], [.. escData.SelectMany(d => d.Scores)])));
        return 0;
    case ["score", var id, var value, .. var name]:
        await runLog.AppendAsync(new ScoreRecord(id, name.FirstOrDefault() ?? "quality", double.Parse(value, CultureInfo.InvariantCulture), DateTimeOffset.UtcNow, "hand"), ct);
        return 0;
    case ["eval", "seed", var cellName, .. var runIds]:
        foreach (var item in EvalRunner.Seed(Cell(cellName), await Task.WhenAll(runIds.Select(r => runLog.ReadAsync(r, ct)))))
            Console.WriteLine(JsonSerializer.Serialize(item, ContractJson.Options));
        return 0;
    case ["eval", "seed-human-fixes", var editsFile]:
        var edits = await new Chargehand.Modules.Oversight.Api.JsonlHumanEditStore(editsFile).ReadAsync(ct);
        foreach (var item in HumanFixEvalSeed.Seed(EvalCell.Load(Path.Combine(root, "evals", "cells.json")), edits, root))
            Console.WriteLine(JsonSerializer.Serialize(item, ContractJson.Options));
        return 0;
    case ["eval", "push", var cellName]:
        var cell = Cell(cellName);
        var items = new List<EvalItem>();
        while (await Console.In.ReadLineAsync(ct) is { } line)
            if (line.Trim().Length > 0)
                items.Add(JsonSerializer.Deserialize<EvalItem>(line, ContractJson.Options)!);
        await Evals().PushAsync(cell.Dataset, items, ct);
        Console.WriteLine($"{items.Count} items -> dataset {cell.Dataset}");
        return 0;
    case ["eval", "support", var examplesFile]:
        return await EvalSupport(examplesFile);
    case ["eval", "score-claims", var claimsFile, .. var scoreOptions]:
        return await EvalScoreClaims(claimsFile, scoreOptions);
    case ["eval", "levers", .. var options]:
        return await EvalLevers(options);
    case ["eval", "gate", var baseRoot, var changeRoot, .. var options]:
        return await EvalGate(Path.GetFullPath(baseRoot), Path.GetFullPath(changeRoot), options);
    case ["prompts", "sync"]:
        return await SyncPrompts();
    case ["extensions", "check", .. var options]:
        return await CheckExtensions(options);
    default:
        Console.Error.WriteLine(Usage);
        return 2;
}

/// <summary>The hosts presets/driven.yaml lets a session reach; none when the preset cannot be read (init and doctor then treat every package host as missing).</summary>
IReadOnlyList<string> DrivenPresetAllow()
{
    var (installRoot, _) = InstallPaths.Resolve(null, Directory.GetCurrentDirectory(), AppContext.BaseDirectory, "");
    try
    {
        return Preset.Load(Path.Combine(installRoot, "presets"), "driven").Driven?.Allow ?? [];
    }
    catch (Exception e) when (e is not OperationCanceledException)
    {
        return [];
    }
}

/// <summary>The server and key the profile's http block names, for a client verb that was given neither.</summary>
(string Url, string Key)? ProfileServer()
{
    try
    {
        var p = Profile.Load(profilePath);
        return p.Http is { } http ? ($"http://{(http.Listen is "0.0.0.0" or "::" ? "127.0.0.1" : http.Listen)}:{http.Port}", p.Secret(http.ApiKeySecret)) : null;
    }
    catch (Exception e) when (e is ChargehandException or InvalidOperationException)
    {
        return null;
    }
}

/// <summary>The container limits of the driven preset, so a benchmark's acceptance check gets what a session's own test run got.</summary>
Chargehand.Bench.AcceptanceLimits BenchLimits()
{
    var (installRoot, _) = InstallPaths.Resolve(null, Directory.GetCurrentDirectory(), AppContext.BaseDirectory, "");
    try
    {
        return Preset.Load(Path.Combine(installRoot, "presets"), "driven").Driven is { } d ? new(d.MemoryMb, d.Cpus, d.Pids) : new(4096, 2, 512);
    }
    catch (Exception e) when (e is not OperationCanceledException)
    {
        return new(4096, 2, 512);
    }
}

/// <summary>The engine a benchmark's acceptance checks start containers with: the runner service when the profile names one, else this machine's Docker.</summary>
(Chargehand.Modules.Runners.Api.IContainerEngine, Chargehand.Modules.Runners.Api.IWorkspaceEngine, Chargehand.Modules.Runners.Api.IOutVolumeEngine) BenchEngines(Profile p)
{
    // A benchmark's acceptance checks read the server's checkouts, so they use a runner that shares its disk (ADR 0058).
    if (p.Driven?.ResolvedRunners().FirstOrDefault(r => r.Workspace == Chargehand.Modules.Runners.Api.WorkspaceMode.Shared) is { } runner)
    {
        var http = new HttpClient { BaseAddress = new Uri(runner.Url) };
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", p.Secret(runner.ApiKeySecret));
        var client = new Chargehand.Modules.Runners.Api.RunnerClient(http);
        return (client, client, client);
    }
    var docker = new Chargehand.Modules.Runners.Api.DockerCliEngine();
    return (docker, docker, docker);
}

async Task<int> Run()
{
    var input = await Console.In.ReadToEndAsync(ct);
    using var doc = JsonDocument.Parse(input);
    var errors = ContractSchemas.Validate(ContractSchemas.Request, doc.RootElement);
    if (errors.Count > 0)
    {
        Console.Error.WriteLine($"invalid request/v1: {string.Join("; ", errors)}");
        Console.Error.WriteLine("""the smallest valid request: {"contract_version":"request/v1","text":"your question","context":{"preset":"default","repository":{"path":"/path/to/checkout","commit":"<git rev-parse HEAD>"}}}""");
        return 2;
    }
    var request = doc.RootElement.Deserialize<RunRequest>(ContractJson.Options)!;

    using var tracing = Tracing();
    ResultContract result;
    try
    {
        var (runtime, runtimeVersion) = await Connect();
        var orchestrator = new Orchestrator(profile.WithLaunchDirectory(Directory.GetCurrentDirectory()), runtime, runtimeVersion, root, runLog, await PromptVersions(), Memory(), services, enhancer: Enhancer());
        result = await orchestrator.RunAsync(request, ct);
    }
    catch (ChargehandException e)
    {
        // The runtime refused before a run started (not running, another version): no prompt was sent, so the chain is empty.
        var failedId = RunIds.New();
        result = new ResultContract("result/v1", failedId, "run", ActivityTraceId.CreateRandom().ToHexString(),
            new PromptChain([], new AsSent("", "", "", DateTimeOffset.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))), ResultStatus.Failed, e.Message, [], [], [], [e.Message], ResultConfidence.None,
            new Usage(0, 0, 0, 0, 0), e.Error)
        { Name = RunNames.Of(failedId) };
    }
    tracing?.ForceFlush(10_000);

    Console.WriteLine(JsonSerializer.Serialize(result, CliJson.Indented));
    return result.Status switch { ResultStatus.Completed => 0, ResultStatus.NeedsInput => 3, _ => 1 };
}

async Task<int> EvalSupport(string examplesFile)
{
    var (runtime, _) = await Connect();
    var outcomes = await SupportEval.RunAsync(runtime, Orchestrator.ParseModel(profile.IntakeModel), SupportEval.Load(examplesFile), ct);
    Console.WriteLine($"judge model: {profile.IntakeModel ?? "the runtime's default"}");
    Console.WriteLine(SupportEval.Report(outcomes));
    return outcomes.All(o => o.Got is not null) ? 0 : 1;
}

async Task<int> EvalScoreClaims(string claimsFile, IReadOnlyList<string> options)
{
    string? Option(string name) => options.SkipWhile(o => o != name).Skip(1).FirstOrDefault();
    if (Option("--repo") is not { } repo || Option("--commit") is not { } commit)
    {
        Console.Error.WriteLine("usage: eval score-claims <claims.jsonl> --repo <dir> --commit <sha> [--out <verdicts.jsonl>]");
        return 2;
    }
    var (runtime, _) = await Connect();
    var scope = new EvidenceScope(Path.GetFullPath(repo), commit, new HashSet<string>(), new HashSet<string>(), "", []);
    var scored = await ClaimScorer.ScoreAsync(runtime, Orchestrator.ParseModel(profile.IntakeModel), ClaimScorer.ReadClaims(File.ReadLines(claimsFile)), scope, ct);
    if (Option("--out") is { } outFile)
        File.WriteAllLines(outFile, ClaimScorer.ToJsonl(scored));
    Console.WriteLine($"judge model: {profile.IntakeModel ?? "the runtime's default"}");
    Console.WriteLine(ClaimScorer.Report(scored));
    return scored.Any(s => s.Outcome == ClaimOutcome.Unchecked) ? 1 : 0;
}

/// <summary>Driven sessions (ADR 0039): null while the profile has them off, so nothing about containers is read or connected.</summary>
Chargehand.Driven.DrivenRun? DrivenRunFor(Orchestrator orchestrator)
{
    // Batch state and the run-token key sit next to the run log (ADR 0043).
    var stateDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "batches");
    // What the operator console reads about a batch (events, sessions, governor decisions, checks) sits there too, one directory per batch.
    var records = new BatchRecords(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "records"));
    if (profile.Driven is not { Enabled: true } driven)
        return new Chargehand.Driven.DrivenRun(profile, runLog, root, null, learning: learning, records: records, routing: orchestrator.Routing,
            contextPolicyDirectory: Chargehand.Modules.Gateway.Api.ContextPolicyFiles.DirectoryFor(profilePath));
    Chargehand.Modules.Runners.Api.IContainerEngine engine;
    Chargehand.Modules.Runners.Api.IWorkspaceEngine workspace;
    Chargehand.Modules.Runners.Api.IHostSource hostSource;
    IReadOnlyList<RunnerSite>? sites = null;
    Chargehand.Modules.Runners.Api.RunnerClient RunnerClientFor(Chargehand.Modules.Runners.Api.DrivenRunnerEntry runner)
    {
        // The client times each call out itself (a control call, or a transfer of repository size), so the HttpClient's 100 seconds must not cut a transfer short (ADR 0058).
        var http = new HttpClient { BaseAddress = new Uri(runner.Url), Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", profile.Secret(runner.ApiKeySecret));
        return new Chargehand.Modules.Runners.Api.RunnerClient(http);
    }
    var bundles = new Chargehand.Modules.Runners.Api.RepositoryBundles(Path.Combine(profile.WorkerRoot, ".driven", "bundles"));
    if (driven.ResolvedRunners() is [var runner, ..])
    {
        var client = RunnerClientFor(runner);
        (engine, workspace, hostSource) = (client, client, client);
    }
    else
    {
        var docker = new Chargehand.Modules.Runners.Api.DockerCliEngine();
        (engine, workspace, hostSource) = (docker, docker, new Chargehand.Modules.Runners.Api.HostProbe(sliceFreeMb: () => Chargehand.Modules.Runners.Api.SliceRoom.FreeMb("/sys/fs/cgroup", Chargehand.Modules.Runners.Api.WalledSlice.Default)));
    }
    // Both engines move files through a volume with a helper started from the session image; without an image no batch starts anyway.
    Chargehand.Modules.Sessions.Api.ISessionVolumes volumes = engine is Chargehand.Modules.Runners.Api.IOutVolumeEngine files && driven.Images is { Count: > 0 } images
        ? new Chargehand.Modules.Sessions.Api.EngineSessionVolumes(files, images[0])
        : new Chargehand.Modules.Sessions.Api.UnavailableSessionVolumes();
    // A profile that names its runners (ADR 0058) gets a pool: each runner has its own client, and its volumes' helper starts the image for its platform.
    if (driven.NamesRunners)
        sites = [.. driven.ResolvedRunners().Select(entry =>
        {
            var client = RunnerClientFor(entry);
            return new RunnerSite(entry, client, entry.Workspace == Chargehand.Modules.Runners.Api.WorkspaceMode.Bundle ? new Chargehand.Modules.Runners.Api.BundleWorkspaceEngine(client, client, bundles) : client, driven.Images is { Count: > 0 } list
                ? new Chargehand.Modules.Sessions.Api.EngineSessionVolumes(client, driven.ImageFor(list[0], entry.Platform))
                : new Chargehand.Modules.Sessions.Api.UnavailableSessionVolumes(), client);
        })];
    // The planning and retro runs belong to the account of the batch they serve (ADR 0050).
    Chargehand.Modules.Batches.Api.PlanRunner childRun = async (request, runId, parentRunId, token) =>
        await orchestrator.RunAsync(request, token, runId, parentRunId: parentRunId, actor: (await runLog.ReadAsync(parentRunId, token)).Start?.Actor);
    return new Chargehand.Driven.DrivenRun(profile, runLog, root, new Chargehand.Driven.DrivenServices(engine, workspace, volumes,
        push => new Chargehand.Modules.Forge.Api.GitHubPullRequests(new HttpClient { BaseAddress = GitHubApiRoot(driven) }, push.TokenAsync),
        driven.TaskSource is { } source ? new Chargehand.Mcp.McpTaskSource(source, mcpPool) : null,
        orchestrator.CheckoutForDrivenAsync, new Chargehand.Verification.GitEvidenceResolver(), profile.Secret, orchestrator.DrivenSupportCheck, Host: hostSource,
        Integration: IntegrationHost(driven), ForgeFor: (remote, token) => new Chargehand.Modules.Forge.Api.GitLabForge(
            new HttpClient { BaseAddress = Chargehand.Modules.Forge.Api.GitLabForge.ApiRoot(remote.Host!, driven.Forge?.BaseUrl) }, token),
        Planner: new Chargehand.Modules.Batches.Api.ModelPlanner(childRun, driven.Planning?.Preset ?? "cheap"),
        Retro: new Chargehand.Modules.Batches.Api.ModelRetro(childRun, driven.Learning?.RetroPreset ?? "cheap"), Runners: sites,
        Autopsy: new Chargehand.Modules.Oversight.Api.ModelAutopsy(childRun.Invoke, driven.Learning?.AutopsyPreset ?? "cheap"),
        AppToken: AppTokens(driven) is { } appTokens ? (remote, token) => appTokens.GetAsync(remote.Owner, remote.Name, token) : null),
        stateDirectory, learning, records,
        profile.ClaudeCode is { ApiFallbackKeySecret: not null, ApiFallbackDailyUsd: { } fallbackUsd }
            ? ApiFallback.For(fallbackUsd, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "api-fallback.json")) : null, orchestrator.Routing,
        contextPolicyDirectory: Chargehand.Modules.Gateway.Api.ContextPolicyFiles.DirectoryFor(profilePath));
}

// GitHub's API root: api.github.com, or the Enterprise host the profile's driven.forge names. The E2E switch exists for scripts/driven-e2e.sh only.
Uri GitHubApiRoot(Chargehand.Config.DrivenSettings driven) =>
    new(Environment.GetEnvironmentVariable("CHARGEHAND_E2E_GITHUB_API") ?? (driven.Forge is { Kind: "github", BaseUrl: { } baseUrl } ? baseUrl.TrimEnd('/') + "/" : "https://api.github.com/"));

// The App's installation tokens for pushing (CHARGEHAND-247), when driven.integrator names the App; the source lives as long as the process, so a token is kept until shortly before it expires.
Chargehand.Modules.Forge.Api.GitHubInstallationTokens? AppTokens(Chargehand.Config.DrivenSettings driven) =>
    driven.Integrator is { AppId: { } appId, PrivateKeySecret: { } privateKeySecret, InstallationId: var installationId }
        ? new Chargehand.Modules.Forge.Api.GitHubInstallationTokens(new HttpClient { BaseAddress = GitHubApiRoot(driven) }, appId, installationId, () => profile.Secret(privateKeySecret), TimeProvider.System)
        : null;

// The App's token source lives as long as the process, so a token is fetched once an hour at most (ADR 0046). The key is read from the secret store only when a token is needed.
Chargehand.Modules.Forge.Api.IIntegrationHost? IntegrationHost(Chargehand.Config.DrivenSettings driven)
{
    if (driven.Integrator is not { AppId: { } appId, PrivateKeySecret: { } privateKeySecret, InstallationId: var installationId })
        return null;
    var api = new HttpClient { BaseAddress = GitHubApiRoot(driven) };
    return new Chargehand.Modules.Forge.Api.GitHubIntegrationHost(api,
        new Chargehand.Modules.Forge.Api.GitHubInstallationTokens(api, appId, installationId, () => profile.Secret(privateKeySecret), TimeProvider.System));
}

// Board intake (ADR 0102): null unless the profile has automation.board. The intake key is read from its file at each call; its state sits next to the run log.
Chargehand.Automation.BoardIntake? BoardIntake()
{
    if (profile.Automation?.Board is not { Url: { } url, KeyFile: { } keyFile } board)
        return null;
    var api = new HttpClient { BaseAddress = new Uri(url.TrimEnd('/') + "/") };
    var state = Chargehand.Automation.BoardState.Load(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "intake", "board.json"));
    return new Chargehand.Automation.BoardIntake(board, new Chargehand.Automation.BoardHost(api, () => File.ReadAllText(keyFile)), runLog,
        new Chargehand.Automation.GitRepositoryHeads(Console.Error.WriteLine, ManagedClones()), state, clones: ManagedClones());
}

// GitHub intake (ADR 0051): null unless the profile has automation.github. It reads and comments as the integrator's GitHub App; its state sits next to the run log.
Chargehand.Automation.GitHubIntake? GitHubIntake(Chargehand.Driven.DrivenRun? drivenRun, IWorkerRuntime sortingRuntime)
{
    if (profile.Automation?.Github is not { } github || profile.Driven is not { Integrator: { AppId: { } appId, PrivateKeySecret: { } privateKeySecret, InstallationId: var installationId } } driven)
    {
        if (profile.Driven?.Integrator is { } noIntake)
            foreach (var gap in Chargehand.Automation.GitHubIntake.MergeChainGaps(profile.Automation?.Github, noIntake, null))
                Console.Error.WriteLine($"chargehand: warning: {gap}");
        return null;
    }
    var api = new HttpClient { BaseAddress = GitHubApiRoot(driven) };
    var tokens = new Chargehand.Modules.Forge.Api.GitHubInstallationTokens(api, appId, installationId, () => profile.Secret(privateKeySecret), TimeProvider.System);
    var directory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "intake");
    var state = Chargehand.Automation.IntakeState.Load(Path.Combine(directory, "github.json"));
    // The App's repositories (discover) and those whose checkout cannot be written are cloned under worker_root and fetched with the App's token, on this host only.
    var clones = new Chargehand.Automation.ManagedClones(profile.ClonesRoot, tokens.GetAsync);
    // An issue the sweep queued in the task pool is not started again by its label; the pool's file is the one the server opens (WAL), and none without http.pool.
    var poolFile = profile.Http?.Pool is { } poolSettings ? poolSettings.Database ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "pool.db") : null;
    var poolStore = poolFile is null ? null : Chargehand.Modules.Pool.Api.SqlitePoolStore.Open(poolFile);
    // The App's own pull requests are reviewed too, and a clean review of one is what lets the integrator enable auto-merge.
    github = github with { AppLogin = github.AppLogin ?? (driven.Integrator.AppSlug is { Length: > 0 } slug ? $"{slug}[bot]" : null) };
    var sourcesFile = Chargehand.Automation.IntakeSources.Load(Path.Combine(directory, "sources.json"));
    foreach (var gap in Chargehand.Automation.GitHubIntake.MergeChainGaps(github, driven.Integrator, sourcesFile))
        Console.Error.WriteLine($"chargehand: warning: {gap}");
    var approver = new Chargehand.Modules.Handover.Api.Integrator(new Chargehand.Modules.Handover.Api.IntegratorPolicy(driven.Integrator), new Chargehand.Modules.Forge.Api.GitHubIntegrationHost(api, tokens), driven.Integrator.CiFix, forge: driven.Forge);
    // The owner's subscription_hold_percent from the console reaches the next batch's gateway without a restart.
    if (drivenRun is not null)
        drivenRun.HoldPercentOverride = () => sourcesFile.Sweep.HoldPercent;
    if (profile.Automation?.Sweep is { Enabled: true } && poolStore is null)
        Console.Error.WriteLine("chargehand: warning: automation.sweep needs http.pool (the sweep queues ready issues there); the sweep is off");
    var intakeHost = new Chargehand.Automation.GitHubIntakeHost(api, tokens);
    var intakeHeads = new Chargehand.Automation.GitRepositoryHeads(Console.Error.WriteLine, clones);
    var trusted = new HashSet<string>(github.AllowedAuthors ?? [], StringComparer.OrdinalIgnoreCase);
    if (github.AppLogin is { Length: > 0 } appLogin)
        trusted.Add(appLogin);
    sweepParts = new Chargehand.Automation.SweepParts(intakeHost, intakeHeads, state, github.Repositories ?? new Dictionary<string, Chargehand.Modules.Intake.Api.AutomationRepository>(), trusted,
        new Chargehand.Automation.ModelSweepSorter(sortingRuntime, Orchestrator.ParseModel(profile.IntakeModel)), profile.Automation?.Sweep ?? new Chargehand.Modules.Intake.Api.SweepSettings(), directory);
    return new Chargehand.Automation.GitHubIntake(github, intakeHost, runLog, intakeHeads, state,
        integrator: new Chargehand.Modules.Handover.Api.IntegratorPolicy(driven.Integrator), sources: sourcesFile, clones: clones,
        subscriptionResetsAt: now => drivenRun?.RateLimitPauses(now) is { Count: > 0 } pauses ? pauses.Max(p => p.ResetsAt) : null,
        poolsRoomAt: drivenRun is null ? null : (path, ct) => drivenRun.PoolsRoomAtAsync(Chargehand.Automation.GitHubIntake.Preset, path, ct),
        pooled: poolStore is null ? null : poolStore.HasOpenItemAsync, approver: approver,
        subgateHoldUntil: github.Subgate is { } subgate ? SubgateHold(subgate) : null);
}

// subgate's admission (off unless automation.github.subgate is set); a bad URL turns it off rather than stopping the server.
Func<CancellationToken, Task<DateTimeOffset?>>? SubgateHold(Chargehand.Modules.Intake.Api.AutomationSubgate subgate)
{
    if (!Uri.TryCreate(subgate.Url.EndsWith('/') ? subgate.Url : subgate.Url + "/", UriKind.Absolute, out var root))
    {
        Console.Error.WriteLine("chargehand: automation.github.subgate.url is not a URL; subgate is off");
        return null;
    }
    var http = new HttpClient { BaseAddress = root, Timeout = TimeSpan.FromSeconds(Math.Max(1, subgate.TimeoutSeconds)) };
    http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", profile.Secret(subgate.TokenSecret));
    return new Chargehand.Automation.SubgateAdmission(http, subgate.Consumer, warn: Console.Error.WriteLine).HoldUntilAsync;
}

// The managed clones a read-only checkout falls back to, fetched with the integrator App's token; null without an App, and the checkout's own commit is used.
Chargehand.Automation.ManagedClones? ManagedClones()
{
    if (profile.Driven is not { Integrator: { AppId: { } appId, PrivateKeySecret: { } privateKeySecret, InstallationId: var installationId } } driven)
        return null;
    var tokens = new Chargehand.Modules.Forge.Api.GitHubInstallationTokens(new HttpClient { BaseAddress = GitHubApiRoot(driven) }, appId, installationId, () => profile.Secret(privateKeySecret), TimeProvider.System);
    return new Chargehand.Automation.ManagedClones(profile.ClonesRoot, tokens.GetAsync);
}

// Scheduled work (ADR 0068): null unless the profile has automation.schedules. Its state sits next to the run log. flaky-tests reads CI history with the forge credential the driven run reads pull requests with.
Func<Chargehand.Automation.IMorningSource, Chargehand.Automation.Scheduler>? Schedules(Chargehand.Driven.DrivenRun? driven)
{
    if (profile.Automation?.Schedules is not { } schedules)
        return null;
    var state = Chargehand.Automation.ScheduleState.Load(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "schedules", "state.json"));
    var flakes = driven is null ? null : new Chargehand.Automation.ForgeFlakeHistory(driven.ReadHost, profile.Driven?.Forge, warn: Console.Error.WriteLine);
    // security-alerts reads the open alerts as the integrator's App (CHARGEHAND-190).
    Chargehand.Automation.ISecurityAlerts? alerts = null;
    if (profile.Driven is { Integrator: { AppId: { } appId, PrivateKeySecret: { } privateKeySecret, InstallationId: var installationId } } drivenSettings)
    {
        var api = new HttpClient { BaseAddress = GitHubApiRoot(drivenSettings) };
        alerts = new Chargehand.Automation.GitHubIntakeHost(api, new Chargehand.Modules.Forge.Api.GitHubInstallationTokens(api, appId, installationId, () => profile.Secret(privateKeySecret), TimeProvider.System));
    }
    var clones = ManagedClones();
    // The batch lane (ADR 0087): the endpoint, model and key item come from the profile; the key is read at each call.
    var batches = schedules.Batch is { } lane
        ? new Chargehand.Automation.ScheduleBatches(lane, new Chargehand.Automation.AnthropicMessageBatches(lane.BaseUrl, () => profile.Secret(lane.KeySecret)),
            new Chargehand.Modules.Ledger.Api.PriceTable(profile.PriceList))
        : null;
    return morning => new Chargehand.Automation.Scheduler(schedules, runLog, new Chargehand.Automation.GitRepositoryHeads(Console.Error.WriteLine, clones), state, new Chargehand.Automation.HttpScheduleNotifier(), morning,
        flakes: flakes, alerts: alerts, clones: clones, batches: batches);
}

// What /v1/health?deep=1 asks besides the model (CHARGEHAND-316): only what the profile configures, each a read. Secrets are read when the probe runs, so an item that is not in the store yet fails that check and not the server's start.
List<DependencyProbe> HealthProbes()
{
    List<DependencyProbe> probes = [];
    if (profile.Driven is { Enabled: true } driven)
    {
        var doctor = new Chargehand.Onboarding.SystemDoctorEnvironment();
        foreach (var runner in driven.ResolvedRunners())
            probes.Add(DependencyHealth.Runner(driven.NamesRunners ? $"runner {runner.Name}" : "runner", ct => doctor.ProbeRunnerAsync(profile, new DrivenRunner(runner.Url, runner.ApiKeySecret), ct)));
        if (driven.Integrator is { AppId: not null, PrivateKeySecret: not null } && AppTokens(driven) is { } tokens)
            probes.Add(DependencyHealth.GitHubApp(tokens));
        if (driven.PushSecret is { } push && driven.Forge is not { Kind: "gitlab" })
            probes.Add(DependencyHealth.PushToken(GitHubApiRoot(driven), () => profile.Secret(push)));
    }
    return probes;
}

// Questions and partial stops sent to a phone (ADR 0077): null unless the profile has automation.notify. Its state sits next to the run log; secrets are read at each call.
Chargehand.Automation.PhoneAnswers? PhoneAnswers() => profile.Automation?.Notify is { } notify
    ? Chargehand.Automation.PhoneAnswers.Create(notify, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "notify", "state.json"), profile.Secret, new Chargehand.Automation.HttpScheduleNotifier())
    : null;

// The console's account view says whether a credential's secret item resolves, never its value.
// ADR 0110 (amendment): CHARGEHAND_PRICE_DATASHEET names another datasheet; "off" keeps only the prices shipped in the build.
PriceRefreshSettings? PriceRefreshFor(string runLogPath)
{
    var named = Environment.GetEnvironmentVariable("CHARGEHAND_PRICE_DATASHEET");
    if (string.Equals(named?.Trim(), "off", StringComparison.OrdinalIgnoreCase))
        return null;
    var url = string.IsNullOrWhiteSpace(named) ? PriceRefresher.DefaultDatasheet : named.Trim();
    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
    {
        Console.Error.WriteLine("chargehand serve: CHARGEHAND_PRICE_DATASHEET is not an http(s) URL; only the prices shipped in this build apply");
        return null;
    }
    return new PriceRefreshSettings(url, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "prices"));
}

bool SecretResolves(string item)
{
    try
    {
        _ = profile.Secret(item);
        return true;
    }
    catch (InvalidOperationException)
    {
        return false;
    }
}

/// <summary>The event log (ADR 0090) of <c>http.events</c>, in <c>events.db</c> beside the run log unless the profile names the file; each producer's token resolved from the secret store.</summary>
EventService? EventLog(EventsSettings? events) =>
    events is null
        ? null
        : new EventService(SqliteEventLog.Open(events.Database ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "events.db")),
            [.. (events.Tokens ?? []).Select(t => (t.Grant(), profile.Secret(t.Secret)))]);

// Signals (P06): off unless http.events.signals.enabled; a judge run is a cheap read-only run of its own, recorded like the autopsy's.
SignalWatcher? SignalWatcherFor(EventsSettings? settings, EventService? events, Orchestrator orchestrator)
{
    if (settings?.Signals is not { Enabled: true, Items: { Count: > 0 } items } signals || events is null)
        return null;
    Chargehand.Modules.Oversight.Api.AutopsyRunner run = (request, runId, parentRunId, token) => orchestrator.RunAsync(request, token, runId, parentRunId: null, actor: null);
    var checker = new Chargehand.Modules.Oversight.Api.SignalChecker([.. items.Select(i => new Chargehand.Modules.Oversight.Api.Signal(i.Id, i.Text))],
        new Chargehand.Modules.Oversight.Api.ModelSignalJudge(run, signals.Preset), signals.MaxChecksPerDay, (_, _) => Task.CompletedTask);
    return new SignalWatcher(events.Log, checker, new Chargehand.Modules.Oversight.Api.SignalHitStore(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "signals", "hits.jsonl")));
}

/// <summary>Restores each new checkout ahead of its agent (ADR 0090), each step in the sandbox sessions use (ADR 0035): pnpm packages go to a content-addressed store of the checkout's own repository beside the checkouts, the only place besides the checkout a step may write, so one repository cannot plant packages another links; NuGet packages go to a per-run staging folder, and only the ones whose signature verifies are promoted, outside the sandbox, into the one shared cache. The network is the profile's <c>sandbox.network</c>, so a cold fill needs it on.</summary>
CacheWarmer? CacheWarmerFor(EventService? events)
{
    if (events is null)
        return null;
    if (profile.Sandbox is { Kind: "none" })
    {
        Console.Error.WriteLine("cache warmer off: sandbox.kind is none, and warming runs a repository's restore unconfined");
        return null;
    }
    var workerRoot = Path.GetFullPath(profile.WorkerRoot);
    var env = new Dictionary<string, string>
    {
        ["pnpm_config_package_import_method"] = "auto",
        ["DOTNET_NOLOGO"] = "1",
        ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
    };
    string[] tools = ["DOTNET_ROOT", "SSL_CERT_FILE", "NODE_EXTRA_CA_CERTS", "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "http_proxy", "https_proxy", "no_proxy"];
    Chargehand.Modules.Research.Api.ISandbox sandbox;
    try { sandbox = Chargehand.Modules.Research.Api.SandboxSelector.Select(profile.Sandbox); }
    catch (ChargehandException e) when (e.Code == ErrorCode.SandboxUnavailable)
    {
        Console.Error.WriteLine($"cache warmer off: {e.Message}");
        return null;
    }
    var runner = new Chargehand.Warming.SandboxedStepRunner(sandbox, profile.Sandbox?.Network ?? false, [.. tools, .. profile.Sandbox?.Env ?? []], env, [], Path.Combine(workerRoot, ".pnpm-stores"));
    var promoter = new Chargehand.Warming.NuGetPromoter(Path.Combine(workerRoot, ".nuget-packages"), Path.Combine(workerRoot, ".nuget-work"), profile.NugetTrustedSigners ?? [], Chargehand.Warming.DotnetProcess.RunAsync);
    return new CacheWarmer(events.Log, Path.Combine(workerRoot, ".checkouts"), runner, promoter: promoter, stagingRoot: Path.Combine(workerRoot, ".nuget-staging"));
}

/// <summary>The runtime conversations reach agents through (ADR 0086): null is the module's scripted agent; <c>acp</c> is the pinned list's agents, each on the key the profile gives it.</summary>
IConversationRuntime? ConversationRuntime(ConversationSettings? conversations, Orchestrator orchestrator) =>
    conversations is { Runtime: "acp" }
        ? new AcpConversationRuntime(AcpAgentCatalog.Load(profile.Acp?.AgentsFile ?? Path.Combine(root, AcpAgentCatalog.FileName)), profile.Acp ?? new AcpSettings(), profile.Secret,
            orchestrator.CheckoutForConversationAsync, new Chargehand.Acp.AcpSandboxLauncher(Chargehand.Modules.Research.Api.SandboxSelector.Select(profile.Sandbox)))
        : null;

/// <summary>The free-model pool for public repositories (ADR 0093), or null without a <c>public_free</c> block. Its key is resolved on the first pool run; the GitHub token, if any, now.</summary>
PublicFreeGate? PublicFree(IWorkerRuntime runtime)
{
    if (profile.PublicFree is not { } settings || runtime is not Chargehand.Runtimes.ClaudeCode.Api.ClaudeCodeWorkerRuntime claude)
        return null;
    var token = settings.GithubTokenSecret is { } item ? profile.Secret(item) : null;
    var pool = new PublicFreePool(settings, new GitHubRepositoryVisibility(new HttpClient { Timeout = TimeSpan.FromSeconds(10) }, token),
        new PublicFreeSwitch(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "limits", "public-free.json")), TimeProvider.System);
    return new PublicFreeGate(profile, pool, () =>
    {
        try
        {
            var key = profile.Secret(settings.ApiKeySecret!);
            return claude.WithCredential(new Chargehand.Runtimes.ClaudeCode.Api.ClaudeCodeCredential(key, Subscription: false), new Uri(settings.BaseUrl!), PublicFreeSettings.KeyHeaderLine(key), prefixProvider: true);
        }
        catch (InvalidOperationException e)
        {
            throw new ChargehandException(ErrorCode.CredentialUnavailable, e.Message, "Check the secret sources for public_free.api_key_secret.");
        }
    });
}

/// <summary>Free models first (ADR 0103): the OpenCode server of the profile's <c>opencode</c> block as the runtime of free attempts, whatever the server runtime is. A server that cannot be reached
/// turns the feature off for this process with a warning, so every run uses its own model.</summary>
async Task<FreeFirstGate?> FreeFirst(IWorkerRuntime paid)
{
    if (profile.FreeFirst is not { } settings || profile.Opencode is not { } oc)
        return null;
    try
    {
        IWorkerRuntime free = paid is OpenCodeWorkerRuntime
            ? paid
            : await OpenCodeWorkerRuntime.ConnectAsync(new OpenCodeClient(new HttpClient { BaseAddress = new Uri(oc.Url) }, profile.Secret(oc.PasswordSecret)), oc.Version, ct);
        var token = settings.GithubTokenSecret is { } item ? profile.Secret(item) : null;
        return new FreeFirstGate(profile, settings, new GitHubRepositoryVisibility(new HttpClient { Timeout = TimeSpan.FromSeconds(10) }, token), free, message => Console.Error.WriteLine($"chargehand: {message}"));
    }
    catch (Exception e) when (e is ChargehandException or HttpRequestException or InvalidOperationException)
    {
        Console.Error.WriteLine($"chargehand: free_first is off: the OpenCode server is not usable ({e.Message})");
        return null;
    }
}

async Task<int> Serve()
{
    if (profile.Http is not { } http)
    {
        Console.Error.WriteLine("profile has no http settings (ADR 0018)");
        return 2;
    }
    using var tracing = Tracing();
    foreach (var deprecated in profile.Automation?.Deprecations() ?? [])
        Console.Error.WriteLine($"chargehand serve: {deprecated}");
    var (runtime, runtimeVersion) = await Connect();
    if (Chargehand.Runtimes.ClaudeCode.Api.AccountRuntimes.Unsupported(runtime, http.Accounts) is { } unsupported)
    {
        Console.Error.WriteLine(unsupported);
        return 2;
    }
    // An account's runs use its own model credential, or are refused (ADR 0053).
    Func<string?, IWorkerRuntime>? runtimeFor = http.Accounts is { Count: > 0 } accounts
        ? new Chargehand.Runtimes.ClaudeCode.Api.AccountRuntimes(runtime, new AccountCredentials(accounts), profile.Secret).For : null;
    if (profile.PublicFree is not null && runtime is not Chargehand.Runtimes.ClaudeCode.Api.ClaudeCodeWorkerRuntime)
    {
        Console.Error.WriteLine("public_free needs the claude_code runtime: OpenCode holds its provider credentials in its own server");
        return 2;
    }
    using var peerClones = PeerClones();
    var events = EventLog(http.Events);
    var orchestrator = new Orchestrator(profile, runtime, runtimeVersion, root, runLog, await PromptVersions(), Memory(), services, enhancer: Enhancer(), runtimeFor: runtimeFor,
        publicFree: PublicFree(runtime), reuseReviews: true, peerClones: peerClones, events: events?.Log, freeFirst: await FreeFirst(runtime));
    var drivenRun = DrivenRunFor(orchestrator);
    var app = ChargehandServer.Create(new ServerSettings(http.Port, profile.Secret(http.ApiKeySecret), Path.Combine(root, "presets"),
        http.Listen, http.AllowedHosts, http.MaxConcurrentRuns, profile.Driven?.MaxSessionCalls ?? 2,
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "batches"), http.Accounts, AccountsCli.KeysFile(runLogPath), Ui: http.Ui,
        Profile: profile, RestartGrace: TimeSpan.FromSeconds((profile.Driven?.Admission ?? new()).RestartGraceSeconds), SecretPresent: SecretResolves, IntakeStatePath: Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "intake", "github.json"),
        InboxDismissalsPath: Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "inbox", "dismissed.json"), DailyWarningPath: Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "limits", "daily-warning.json"), RunApprovalPath: Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "limits", "run-approval.json"), Access: http.CloudflareAccess, ProxySignIn: http.ProxySignIn, Probes: HealthProbes(),
        Conversations: http.Conversations, ConversationsDirectory: Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "conversations"),
        ConversationRuntime: ConversationRuntime(http.Conversations, orchestrator), Events: events, Warmer: CacheWarmerFor(events), Signals: SignalWatcherFor(http.Events, events, orchestrator),
        PriceRefresh: PriceRefreshFor(runLogPath), PoolClones: http.Pool is null ? null : ManagedClones(),
        Pool: http.Pool is { } pool ? pool with { Database = pool.Database ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "pool.db") } : null),
        orchestrator, runLog, drivenRun, GitHubIntake(drivenRun, runtime), Schedules(drivenRun), PhoneAnswers(), sweepParts, BoardIntake());
    await app.StartAsync(ct);
    Console.Error.WriteLine($"chargehand serve: {string.Join(", ", app.Urls)} (/v1/runs, MCP /v1/mcp{(http.Ui ? ", console /console/" : "")})");
    await app.WaitForShutdownAsync(ct);
    return 0;
}

/// <summary>The orchestrate tool over stdio (ADR 0027): stdout carries only MCP messages, so nothing here writes to it.</summary>
async Task<int> Mcp()
{
    using var tracing = Tracing();
    foreach (var deprecated in profile.Automation?.Deprecations() ?? [])
        Console.Error.WriteLine($"chargehand serve: {deprecated}");
    IWorkerRuntime runtime;
    string runtimeVersion;
    try
    {
        (runtime, runtimeVersion) = await Connect();
    }
    catch (ChargehandException e)
    {
        // A client that sees the process die shows no tools and no reason; answer initialize and fail each call with the reason.
        Console.Error.WriteLine($"chargehand mcp: {e.Message} {e.Action}");
        (runtime, runtimeVersion) = (new UnavailableRuntime(e), "unavailable");
    }
    var orchestrator = new Orchestrator(profile.WithLaunchDirectory(Directory.GetCurrentDirectory()), runtime, runtimeVersion, root, runLog, await PromptVersions(), Memory(), services, enhancer: Enhancer());
    using var host = ChargehandServer.CreateStdio(Path.Combine(root, "presets"), orchestrator, Console.OpenStandardInput(), Console.OpenStandardOutput());
    // The transport stops the host when the client closes stdin.
    await host.RunAsync(ct);
    return 0;
}

/// <summary>Prompt CI (ADR 0019): the affected cells' items, paired under the base and the change, and one verdict.</summary>
async Task<int> EvalGate(string baseRoot, string changeRoot, IReadOnlyList<string> options)
{
    string? Option(string name) => options.SkipWhile(o => o != name).Skip(1).FirstOrDefault();
    // The cells (and their tolerances) come from the trusted checkout, never from the change under test.
    var all = EvalCell.Load(Option("--cells-file") ?? Path.Combine(root, "evals", "cells.json"));
    IReadOnlyList<string> uncovered = [];
    IReadOnlyList<EvalCell> cells;
    if (Option("--cells") is { } names)
        cells = [.. names.Split(',').Select(n => all.FirstOrDefault(c => c.Name == n) ?? throw new ArgumentException($"no eval cell {n}"))];
    else
        (cells, uncovered) = EvalRunner.Affected(all, Option("--changed-files") is { } f ? File.ReadAllLines(f) : []);
    IReadOnlyList<string> fresh = [];
    // The change's own cells only recognise files new in the change (EvalRunner.NewInChange); they never set a tolerance.
    if (Option("--change-cells-file") is { } changeCells && File.Exists(changeCells))
        (uncovered, fresh) = EvalRunner.NewInChange(uncovered, EvalCell.Load(changeCells), f => File.Exists(Path.Combine(baseRoot, f)));
    var trade = Option("--pr-body") is { } body ? Gate.ParseTrade(File.ReadAllText(body)) : null;
    var name = Option("--name") ?? $"eval-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}";

    using var tracing = Tracing();
    foreach (var deprecated in profile.Automation?.Deprecations() ?? [])
        Console.Error.WriteLine($"chargehand serve: {deprecated}");
    var (runtime, runtimeVersion) = await Connect();
    var langfuse = EvalsOrNull();
    // Evals never use memory (ADR 0008), and each arm reads prompts/ and presets/ from its own root.
    var runner = new EvalRunner(r => new Orchestrator(profile, runtime, runtimeVersion, r, runLog, new Dictionary<string, int>()), runtime, profile.IntakeModel,
        runLog, langfuse, () => tracing?.ForceFlush(10_000), Console.Out);
    var verdicts = new List<Verdict>();
    try
    {
        foreach (var cell in cells)
            verdicts.Add(await runner.RunAsync(cell, await CellItems(cell, langfuse, ct), baseRoot, changeRoot, name, trade, ct));
    }
    catch (DatasetNotFoundException e)
    {
        // Fails the check with a plain message: the last line is what scripts/prompt-ci.sh posts as the commit status.
        Console.Error.WriteLine(e.Action);
        Console.WriteLine($"prompt-ci: failure: {e.Message}");
        return 1;
    }

    Console.WriteLine();
    Console.WriteLine("| cell | items | quality change | t | cost change | t | verdict |");
    Console.WriteLine("|---|---|---|---|---|---|---|");
    foreach (var v in verdicts)
        Console.WriteLine($"| {v.Cell} | {v.Items} | {v.QualityDelta:+0.000;-0.000} | {v.QualityT:0.00} | {v.CostChange:+0%;-0%} | {v.CostT:0.00} | {(v.Blocked ? "BLOCK" : "pass")}: {v.Reason} |");
    var allowUncovered = options.Contains("--allow-uncovered");
    var blockedByUncovered = uncovered.Count > 0 && !allowUncovered;
    foreach (var v in verdicts.Where(v => v is { Items: 0, Blocked: false }))
        Console.WriteLine($"::warning title=prompt-ci::{v.Cell}: {v.Reason}");
    foreach (var f in uncovered)
        Console.WriteLine($"uncovered: {f} (no eval cell gates it{(blockedByUncovered ? "" : "; allowed")})");
    foreach (var f in fresh)
        Console.WriteLine($"new: {f} (no base to compare; the change's eval cell gates it once merged)");
    var blocked = verdicts.Where(v => v.Blocked).ToList();
    var description = Gate.Describe(verdicts, uncovered, fresh, allowUncovered);
    // Last line for scripts/prompt-ci.sh: the commit status (a status description holds at most 140 characters).
    Console.WriteLine($"prompt-ci: {(blocked.Count > 0 || blockedByUncovered ? "failure" : "success")}: {(description.Length > 140 ? description[..137] + "..." : description)}");
    return blocked.Count > 0 || blockedByUncovered ? 1 : 0;
}

/// <summary>Issue #780: each lever's prompts/ and presets/ paired against this checkout's over the cells' items.</summary>
async Task<int> EvalLevers(IReadOnlyList<string> options)
{
    string? Option(string name) => options.SkipWhile(o => o != name).Skip(1).FirstOrDefault();
    var all = EvalCell.Load(Path.Combine(root, "evals", "cells.json"));
    var cells = Option("--cells") is { } names
        ? [.. names.Split(',').Select(n => all.FirstOrDefault(c => c.Name == n) ?? throw new ArgumentException($"no eval cell {n}"))]
        : all.Where(c => c.Kind != "intake").ToList();
    var leverFile = Path.GetFullPath(Option("--levers") ?? Path.Combine(root, "evals", "levers.json"));
    var name = Option("--name") ?? $"levers-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}";
    var pass = Option("--pass") is { } q ? double.Parse(q, CultureInfo.InvariantCulture) : LeverBench.DefaultPassQuality;
    var work = Path.GetFullPath(Option("--work") ?? Path.Combine(root, "runs", "levers", name));

    using var tracing = Tracing();
    var (runtime, runtimeVersion) = await Connect();
    var langfuse = EvalsOrNull();
    var runner = new EvalRunner(r => new Orchestrator(profile, runtime, runtimeVersion, r, runLog, new Dictionary<string, int>()), runtime, profile.IntakeModel,
        runLog, langfuse, () => tracing?.ForceFlush(10_000), Console.Out);
    var rows = await LeverBench.RunAsync(runner, cells, Lever.Load(leverFile), Path.GetDirectoryName(leverFile)!, async c => await CellItems(c, langfuse, ct),
        root, work, name, pass, ct);
    Console.WriteLine();
    Console.Write(LeverBench.Table(rows));
    return 0;
}

EvalCell Cell(string name) =>
    EvalCell.Load(Path.Combine(root, "evals", "cells.json")).FirstOrDefault(c => c.Name == name) ?? throw new ArgumentException($"no eval cell {name} in evals/cells.json");

async Task<(IWorkerRuntime Runtime, string Version)> Connect()
{
    var kind = RuntimeSelector.Select(profile.Runtime, Environment.GetEnvironmentVariable("CHARGEHAND_RUNTIME"), RuntimeSelector.OnPath, profile.RuntimeBlocks);
    if (kind == RuntimeKind.Acp)
    {
        // ADR 0086: the agent comes from the pinned list, its key from a secret item, and the sandbox is chosen now so a machine without one refuses the run before it starts.
        var agent = AcpAgentCatalog.Load(profile.Acp?.AgentsFile ?? Path.Combine(root, AcpAgentCatalog.FileName))
            .Get(RuntimeSelector.AcpAgent(profile.Runtime, Environment.GetEnvironmentVariable("CHARGEHAND_RUNTIME"))!);
        var acp = new Chargehand.Acp.AcpWorkerRuntime(agent, AcpLaunchEnvironment.Build(agent, profile.Acp?.CredentialFor(agent.Id), profile.Secret), Chargehand.Modules.Research.Api.SandboxSelector.Select(profile.Sandbox));
        return (acp, acp.Version);
    }
    if (kind == RuntimeKind.ClaudeCode)
    {
        var cc = profile.ClaudeCode ?? ClaudeCodeSettings.Detect(item =>
        {
            try { profile.Secret(item); return true; }
            catch (InvalidOperationException) { return false; }
        });
        cc.CheckApiFallback();
        var credential = (cc.ApiKeySecret, cc.OauthTokenSecret) switch
        {
            ({ } key, null) => new ClaudeCodeCredential(profile.Secret(key), Subscription: false),
            (null, { } token) => new ClaudeCodeCredential(profile.Secret(token), Subscription: true),
            (null, null) => ClaudeCodeCredential.CliLogin,
            _ => throw new ChargehandException(ErrorCode.InvalidRequest, "claude_code takes at most one of api_key_secret and oauth_token_secret",
                "Set one of claude_code.api_key_secret and claude_code.oauth_token_secret in the profile, not both."),
        };
        var headers = cc.CustomHeadersSecret is { } headersItem ? cc.CustomHeaders(profile.Secret(headersItem)) : null;
        // Issue #632: the fallback's day of spend outlives a restart beside the run log, so its cap holds across them.
        var fallback = credential.Subscription && cc.ApiFallbackKeySecret is { } fallbackItem
            ? new ClaudeCodeFallback(profile.Secret(fallbackItem), cc.ApiFallbackBaseUrl is null ? null : new Uri(cc.ApiFallbackBaseUrl),
                ApiFallback.For(cc.ApiFallbackDailyUsd!.Value, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(runLogPath))!, "api-fallback.json")),
                cc.ApiIgnoreKeySecret is { } ignoreItem ? profile.Secret(ignoreItem) : null)
            : null;
        var claude = await ClaudeCodeWorkerRuntime.ConnectAsync(cc.Binary, cc.Version, credential, ct, cc.BaseUrl is null ? null : new Uri(cc.BaseUrl), headers, fallback);
        return (claude, claude.Version);
    }
    IOpenCodeClient client;
    if (profile.Opencode is { } oc)
        client = new OpenCodeClient(new HttpClient { BaseAddress = new Uri(oc.Url) }, profile.Secret(oc.PasswordSecret));
    else
    {
        // No opencode block (ADR 0030): chargehand starts its own server and stops it when this process exits.
        var server = await OpenCodeServerProcess.StartAsync("opencode", OpenCodeServerProcess.DefaultState(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify)), ct);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => server.Dispose();
        client = server.Client();
    }
    var runtime = await OpenCodeWorkerRuntime.ConnectAsync(client, profile.Opencode?.Version ?? OpenCodeWorkerRuntime.PinnedVersion, ct);
    return (runtime, runtime.Version);
}

MemoryStack? Memory() => MemoryStacks.From(profile.Memory, mcpPool);

IPromptEnhancer? Enhancer() => PromptEnhancers.From(profile.PromptEnhancer, mcpPool);

// Resolves gh:owner/name for an account with public_clone (CHARGEHAND-683); null leaves such a path refused, as any other outside repository_roots.
PeerCloneManager? PeerClones()
{
    if (profile.PeerClone is not { TokenSecret: { } tokenSecret } peerClone)
        return null;
    var http = new HttpClient { BaseAddress = new Uri("https://api.github.com/") };
    var size = new GitHubRepositorySize(http, _ => Task.FromResult(profile.Secret(tokenSecret)));
    return new PeerCloneManager(peerClone, size,
        (slug, _) => Task.FromResult($"https://x-access-token:{profile.Secret(tokenSecret)}@github.com/{slug}.git"));
}

/// <summary>Setup mistakes before a run: <c>--preset</c> narrows the services check to one preset, <c>--probe</c> adds one real recall per memory.</summary>
async Task<int> CheckExtensions(IReadOnlyList<string> options)
{
    string? preset = null, probe = null;
    for (var i = 0; i < options.Count; i += 2)
    {
        var value = i + 1 < options.Count ? options[i + 1] : null;
        switch (options[i])
        {
            case "--preset" when value is not null:
                preset = value;
                break;
            case "--probe" when value is not null:
                probe = value;
                break;
            default:
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }
    IReadOnlyList<Preset> presets;
    IReadOnlyList<string> presetProblems;
    try
    {
        (presets, presetProblems) = ExtensionsCheck.LoadPresets(Path.Combine(root, "presets"), preset);
    }
    catch (ChargehandException e)
    {
        Console.Error.WriteLine(e.Message);
        Console.Error.WriteLine(e.Action);
        return 2;
    }
    ExtensionsCheckResult result;
    try
    {
        result = await ExtensionsCheck.RunAsync(profile, presets, mcpPool, probe, ct);
    }
    catch (OperationCanceledException)
    {
        Console.Error.WriteLine("extensions check: cancelled");
        return 1;
    }
    foreach (var line in result.Lines.Concat(presetProblems))
        Console.WriteLine(line);
    return result.Ok && presetProblems.Count == 0 ? 0 : 1;
}

async Task<int> Show(string runId)
{
    var (start, run, calls) = await runLog.ReadAsync(runId, ct);
    if (start is null && run is null && calls.Count == 0)
    {
        Console.Error.WriteLine($"no run {runId} in {runLogPath}");
        return 1;
    }
    if (run is null && start is not null)
        Console.WriteLine($"{start.RunId}  preset={start.Request.Context.Preset}  status={(start.OwnerAlive() ? "running" : "lost")}  started={start.Started:u}  pid={start.Pid}  name={RunNames.Of(start.RunId)}");
    if (run is not null)
        Console.WriteLine($"{run.RunId}  preset={run.Preset}  intake={run.IntakeAction ?? "needs_input"}  status={run.Result.Status}  " +
                          $"{(run.Finished - run.Started).TotalSeconds:0.0}s  usd={run.Result.Usage.Usd}  claims={run.Result.Claims.Count}  open={run.Result.OpenQuestions.Count}  name={RunNames.Of(run.RunId)}");
    foreach (var line in run?.Extensions?.Lines() ?? [])
        Console.WriteLine(line);
    Console.WriteLine("node     kind     model                       prompt   cached  cache%   out+rsn  latency     usd");
    foreach (var c in calls)
        Console.WriteLine($"{c.NodeId,-8} {c.Kind,-8} {c.Model,-27} {c.PromptTokens,7} {c.Tokens?.CacheRead,8} {c.CacheRate,6:P0} {c.Tokens?.Output + c.Tokens?.Reasoning,8} {c.LatencyMs / 1000,6:0.0}s {c.Usd,8:0.000000}");
    return 0;
}

async Task<int> Reconcile(string runId)
{
    var calls = (await runLog.ReadAsync(runId, ct)).Calls;
    var rows = new List<SpendRow>();
    while (await Console.In.ReadLineAsync(ct) is { } line)
        if (line.Trim().Length > 0)
            rows.Add(JsonSerializer.Deserialize<SpendRow>(line, Profile.Json)!);
    var r = Reconciler.Match(calls, rows);
    foreach (var (call, row) in r.Matches)
        Console.WriteLine($"{call.MessageId ?? call.Kind,-32} own={call.Usd,10:0.000000} gateway={row?.Spend,10:0.000000}");
    Console.WriteLine($"own={r.OwnUsd:0.000000} gateway={r.GatewayUsd:0.000000} unmatched_calls={r.Unmatched} spend_rows={rows.Count}");
    return r.Unmatched == 0 ? 0 : 1;
}

async Task<int> SyncPrompts()
{
    using var lf = LangfuseKeys() is { } k ? new LangfusePrompts(k.BaseUrl, k.PublicKey, k.SecretKey) : throw new InvalidOperationException("profile has no telemetry settings");
    var registry = new PromptRegistry(Path.Combine(root, "prompts"));
    foreach (var file in Directory.GetFiles(Path.Combine(root, "prompts"), "*.md", SearchOption.AllDirectories).Order())
    {
        var name = Path.GetRelativePath(Path.Combine(root, "prompts"), file)[..^3].Replace('\\', '/');
        var block = registry.Get(name);
        Console.WriteLine($"{name} {block.Version} {LangfusePrompts.Label(block.Sha256)} -> langfuse v{await lf.SyncAsync(block, ct)}");
    }
    return 0;
}

async Task<IReadOnlyDictionary<string, int>> PromptVersions()
{
    var versions = new Dictionary<string, int>();
    if (LangfuseKeys() is not { } k)
        return versions;
    using var lf = new LangfusePrompts(k.BaseUrl, k.PublicKey, k.SecretKey);
    var registry = new PromptRegistry(Path.Combine(root, "prompts"));
    foreach (var name in new[] { "intake/task-spec", $"core/{Orchestrator.NodeKindName}" })
    {
        var block = registry.Get(name);
        try
        {
            if (await lf.FindAsync(block, ct) is { } v)
                versions[block.Sha256] = v;
        }
        catch (HttpRequestException)
        {
            // Linking is optional; a run never fails because the prompt mirror is unreachable.
        }
    }
    return versions;
}

/// <summary>The orchestrator's Langfuse project (from the tracing endpoint) and its key pair, or null without telemetry.</summary>
(Uri BaseUrl, string PublicKey, string SecretKey)? LangfuseKeys() =>
    profile.Telemetry is { } t
        ? (new Uri(t.OtlpEndpoint[..t.OtlpEndpoint.IndexOf("/api/public/otel", StringComparison.Ordinal)] + "/"), profile.Secret(t.PublicKeySecret), profile.Secret(t.SecretKeySecret))
        : null;

/// <summary>Eval items, dataset runs and scores live in Langfuse (ADR 0019).</summary>
LangfuseEvals Evals() => EvalsOrNull() ?? throw new InvalidOperationException("profile has no telemetry settings (Langfuse holds the eval items pushed with `eval push`)");

LangfuseEvals? EvalsOrNull() => LangfuseKeys() is { } k
    ? new LangfuseEvals(new HttpClient { BaseAddress = k.BaseUrl }, k.PublicKey, k.SecretKey)
    : null;

/// <summary>A cell's items: the repository's evals/items file when there is one, else Langfuse, else none (the gate then skips the cell loudly).</summary>
async Task<IReadOnlyList<EvalItem>> CellItems(EvalCell cell, LangfuseEvals? langfuse, CancellationToken token) =>
    LocalEvalItems.Read(Path.Combine(root, "evals"), cell.Dataset) ?? (langfuse is null ? [] : await langfuse.ItemsAsync(cell.Dataset, token));

TracerProvider? Tracing()
{
    if (profile.Telemetry is not { } t)
        return null;
    var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{profile.Secret(t.PublicKeySecret)}:{profile.Secret(t.SecretKeySecret)}"));
    return Sdk.CreateTracerProviderBuilder()
        .SetResourceBuilder(ResourceBuilder.CreateDefault().AddService("chargehand", serviceVersion: typeof(Orchestrator).Assembly.GetName().Version?.ToString()))
        .AddSource(Telemetry.Source.Name)
        .AddOtlpExporter(o =>
        {
            o.Endpoint = new Uri(t.OtlpEndpoint);
            o.Protocol = OtlpExportProtocol.HttpProtobuf;
            o.Headers = $"Authorization=Basic {basic}";
        })
        .Build();
}

/// <summary>The options the CLI prints a result with, built once (CA1869).</summary>
file static class CliJson
{
    public static readonly JsonSerializerOptions Indented = new(ContractJson.Options) { WriteIndented = true };
}
