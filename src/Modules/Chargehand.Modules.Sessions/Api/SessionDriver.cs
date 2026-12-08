using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Chargehand.Modules.Oversight.Api;
using Chargehand.Modules.Runners.Api;

namespace Chargehand.Modules.Sessions.Api;

/// <summary>Runs headless Claude Code on the <c>change</c> skill inside a session container (ADR 0039), watches its stream, ends it when it
/// stalls or passes its token cap, and leaves three files in the output directory: <c>stream.jsonl</c> (secrets redacted), <c>chargehand.bundle</c>
/// (the session's branch) and <c>driven-report.json</c> (the report the session printed), plus <c>session-outcome.json</c>. A session that is stopped has its working tree
/// committed to the branch first (a <c>WIP:</c> commit), so what it wrote is not lost; one that finds <c>seed.bundle</c> in the output directory starts from that branch (ADR 0044).</summary>
public static partial class SessionDriver
{
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(5);

    /// <summary>How often the driver measures the branch's diff for the governor's no-growth rule; a measure is taken only when a turn has passed since the last.</summary>
    private static readonly TimeSpan DiffEvery = TimeSpan.FromSeconds(30);

    /// <summary>The governor decisions <c>session-outcome.json</c> carries; the log file has every one.</summary>
    public const int MaxGovernorDecisions = 50;

    public const string GovernorFile = ContainerTemplate.GovernorFile;

    /// <summary>The reason of a session whose branch still failed a repository check or an acceptance criterion after its retries.</summary>
    public const string ChecksFailed = "checks_failed";

    private static readonly SessionsJsonContext LineJson = new(new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });

    private static readonly SessionsJsonContext OutcomeJson = new(new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true });

    /// <summary>Claude Code's argument list; the session's own turns go through <see cref="ISessionAgent"/>.</summary>
    /// <param name="settingsFile">Claude Code settings with the goal reminder's hook; null: none.</param>
    /// <param name="resume">The session to resume and its next turn (the check gate's feedback); null: a new session on the goal.</param>
    public static IReadOnlyList<string> ClaudeArgs(SessionTask task, string pluginDirectory, string mcpConfigFile, string promptFile, string? settingsFile = null,
        (string SessionId, string Prompt)? resume = null)
    {
        var turn = new AgentTurn(task, pluginDirectory, mcpConfigFile, promptFile, settingsFile, "", null);
        return resume is { } r ? ClaudeCodeAgent.Instance.ResumedTurn(turn, r.SessionId, r.Prompt) : ClaudeCodeAgent.Instance.FirstTurn(turn);
    }

    public static string McpConfig(string url, string token) =>
        JsonSerializer.Serialize(new McpConfigFile(new McpConfigServers(new McpConfigServer("http", url, new McpConfigHeaders($"Bearer {token}")))), SessionsJsonContext.Default.McpConfigFile);

    public static async Task<SessionOutcome> RunAsync(SessionOptions options, CancellationToken ct)
    {
        Directory.CreateDirectory(options.OutDirectory);
        var task = options.Task;
        // The commit the workspace starts at: what "commits made" is counted from, whether or not a seed moves the branch past it.
        var start = (await Git(options.WorkDirectory, ["rev-parse", "--verify", "--quiet", "HEAD"], ct)) is { Exit: 0 } head ? head.Stdout.Trim() : null;
        await SeedAsync(options, ct);
        // The head the session itself starts from, after a seed: still there at the end means the session made no commit.
        var from = (await Git(options.WorkDirectory, ["rev-parse", "--verify", "--quiet", "HEAD"], ct)) is { Exit: 0 } seeded ? seeded.Stdout.Trim() : null;
        var scratch = Directory.CreateTempSubdirectory("chargehand-session-");
        try
        {
            var promptFile = Path.Combine(scratch.FullName, "prompt.md");
            await File.WriteAllTextAsync(promptFile, options.PromptText, ct);
            var mcpFile = Path.Combine(scratch.FullName, "mcp.json");
            await WritePrivate(mcpFile, !task.Bare && options.McpUrl is { } url && options.McpToken is { } token ? McpConfig(url, token) : """{"mcpServers":{}}""", ct);

            var started = DateTimeOffset.UtcNow;
            IReadOnlyList<string> rules = task.Bare ? [] : await SessionChecks.RulesAsync(options.WorkDirectory, start, ct);
            var reminder = task.Bare || !options.Command.Agent.SupportsGoalReminder ? null : GoalReminder.For(task, started);
            var files = new Files(mcpFile, promptFile, reminder is null ? null : Path.Combine(scratch.FullName, "settings.json"), Path.Combine(scratch.FullName, "reminder.json"));
            if (files.Settings is not null)
                await File.WriteAllTextAsync(files.Settings, GoalReminder.Settings(), ct);
            var detector = new StallDetector(TimeSpan.FromSeconds(task.NoProgressSeconds), 5, task.MaxTurns, TimeSpan.FromMinutes(task.MaxMinutes), started);
            await using var stream = new StreamWriter(new FileStream(Path.Combine(options.OutDirectory, "stream.jsonl"), FileMode.Create, FileAccess.Write), new UTF8Encoding(false));
            var governor = !task.Bare && task.Governor is { Mode: not GovernorMode.Off } governed ? new Governor(governed) : null;
            await using var governorLog = governor is null ? null
                : new StreamWriter(new FileStream(Path.Combine(options.OutDirectory, GovernorFile), FileMode.Create, FileAccess.Write), new UTF8Encoding(false));
            var run = new Run(options, stream, detector, governor, governorLog, new SemaphoreSlim(1, 1),
                reminder is null ? null : new Reminding(reminder, files.Reminder, GoalReminder.Text(task, rules)));

            await run.DriveWaitingAsync(() => StartInfo(options, files, null), resume => StartInfo(options, files, resume), start, started, ct);
            var checks = await run.GateAsync(rules, start, resume => StartInfo(options, files, resume), ct);
            await run.CommitAsync(start, from, resume => StartInfo(options, files, resume), ct);
            await run.ReportAsync(start, resume => StartInfo(options, files, resume), ct);
            return await run.FinishAsync(start, checks, ct);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    /// <summary>The scratch files an agent process is started with; <c>Settings</c> is null when no reminder is set.</summary>
    private sealed record Files(string Mcp, string Prompt, string? Settings, string Reminder);

    private static ProcessStartInfo StartInfo(SessionOptions options, Files files, (string SessionId, string Prompt)? resume)
    {
        var psi = new ProcessStartInfo(options.Command.File)
        {
            WorkingDirectory = options.WorkDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        var agent = options.Command.Agent;
        var turn = new AgentTurn(options.Task, options.PluginDirectory, files.Mcp, files.Prompt, files.Settings, options.PromptText, options.Task.Bare ? null : options.McpUrl);
        foreach (var a in options.Command.LeadingArgs.Concat(resume is { } r ? agent.ResumedTurn(turn, r.SessionId, r.Prompt) : agent.FirstTurn(turn)))
            psi.ArgumentList.Add(a);
        if (!options.Task.Bare)
        {
            psi.Environment["CHARGEHAND_BRANCH"] = options.Task.Branch;
            psi.Environment["CHARGEHAND_DRIVEN"] = "1";
        }
        if (files.Settings is not null)
            psi.Environment[GoalReminder.FileVariable] = files.Reminder;
        return psi;
    }

    private static (bool RateLimited, bool Budget) Refused(ISessionAgent agent, Tally tally)
    {
        var budget = tally.ResultIsError && GatewayRefusal.IsBudget(tally.ResultText);
        return (budget || (tally.ResultIsError && agent.IsUsageLimit(tally.ResultText, tally.ResultApiStatus)), budget);
    }

    /// <summary>The session's status and reason: the cause it was stopped for, else a branch that failed the check gate, else what the stream's result and the questions say.</summary>
    private static (SessionStatus Status, string Reason) Conclude(ISessionAgent agent, StopCause stoppedBy, Tally tally, IReadOnlyList<string> questions, bool checksFailed = false)
    {
        if (stoppedBy.Cause is null && checksFailed)
            return (SessionStatus.Failed, ChecksFailed);
        var (rateLimited, budget) = Refused(agent, tally);
        var status = stoppedBy.Cause?.Status
            ?? (rateLimited ? SessionStatus.RateLimited : questions.Count > 0 ? SessionStatus.NeedsInput : tally.HasResult && !tally.ResultIsError ? SessionStatus.Completed : SessionStatus.Failed);
        var reason = stoppedBy.Cause?.Reason ?? (status == SessionStatus.RateLimited ? (budget ? GatewayRefusal.BudgetReason : "rate_limited") : status == SessionStatus.Failed ? (tally.HasResult ? "session_error" : "no_result") : "");
        return (status, reason);
    }

    /// <summary>Keeps <see cref="ContainerTemplate.UsageFile"/> current for the host's poll. It is written beside and renamed, so a read never sees half a file; a failed write only
    /// delays the host's view, never the session.</summary>
    private static void WriteUsage(string directory, SessionUsage usage, ref SessionUsage? last)
    {
        if (usage == last)
            return;
        try
        {
            var file = Path.Combine(directory, ContainerTemplate.UsageFile);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(usage, OutcomeJson.SessionUsage));
            File.Move(file + ".tmp", file, overwrite: true);
            last = usage;
        }
        catch (IOException)
        {
        }
    }

    private static async Task WritePrivate(string path, string text, CancellationToken ct)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        await using var writer = new StreamWriter(new FileStream(path, options));
        await writer.WriteAsync(text.AsMemory(), ct);
    }

    private static void Interrupt(Process process)
    {
        try
        {
            using var kill = Process.Start(new ProcessStartInfo("kill", ["-INT", process.Id.ToString(CultureInfo.InvariantCulture)]) { RedirectStandardError = true });
            kill?.WaitForExit(2000);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The grace period ends in a kill either way.
        }
    }

    internal static string Redact(string text, IReadOnlyList<string> secrets)
    {
        foreach (var secret in secrets)
            if (secret.Length >= 8)
                text = text.Replace(secret, "[redacted]", StringComparison.Ordinal);
        return text;
    }
}
