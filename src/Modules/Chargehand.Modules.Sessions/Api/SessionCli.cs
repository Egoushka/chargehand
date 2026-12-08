using System.Text.Json;
using System.Text.Json.Serialization;
using Chargehand.Kernel;

namespace Chargehand.Modules.Sessions.Api;

/// <summary><c>chargehand session</c>: the command a session container runs (ADR 0039). It reads <c>/out/task.json</c> (written by the runner's
/// side before the container starts), runs <see cref="SessionDriver"/> in <c>/work</c> and leaves its files in <c>/out</c>. The outcome file, not the
/// exit code, is the record: the exit code is 0 when the session completed or needs input, 1 otherwise. <c>--probe &lt;file&gt;</c> instead measures the image's tools and writes the manifest the
/// environment note reads (ADR 0048); the image build runs it.</summary>
public static class SessionCli
{
    internal static readonly SessionsJsonContext Context = new(new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        // The server and the session image deploy separately: a field one side learned first must not stop the other (task.json, session-usage.json).
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    });

    /// <summary>The options of <c>task.json</c> and <c>session-usage.json</c>, bound to the session's source-generated types.</summary>
    public static JsonSerializerOptions Json => Context.Options;

    /// <summary>Appended to Claude Code's system prompt. It lives in code, in the trusted build, so a pull request cannot change how the
    /// session that reviews it is told to behave (the same reason as the support judge's prompt).</summary>
    public const string DefaultPrompt = """
        You are running headless inside a container, on a task chargehand started. There is no person to answer questions.
        Follow the /chargehand:change steps as written, with these changes:
        - Where a step would ask the user something about the goal, stop working and print a line `NEEDS_INPUT:` followed by the questions, one per line. Then finish.
        - The branch named in the environment variable CHARGEHAND_BRANCH already exists and is checked out: use it instead of choosing a `change/<slug>` name.
        - Research and review call `orchestrate` with contract_version, text and context as top-level arguments (no `request` wrapper), and context.repository = {path: $CHARGEHAND_REPOSITORY_PATH, commit: $CHARGEHAND_BASE_COMMIT} (never /work or HEAD; the review's
          diff is `git diff $CHARGEHAND_BASE_COMMIT..HEAD`). A call that returns a run id instead of result/v1 is still running: call the `result` tool with that run_id until it
          returns result/v1. If a call is refused, fix it from the error once.
        - Research is help, not a gate: if it still fails, is refused, comes back needs_input or denied, or chargehand is unreachable, continue without research, read the code
          yourself, and say in the final summary that research was not available and why. Never print `NEEDS_INPUT:` for a chargehand call and never ask for a tool permission.
        - A review that comes back needs_input, failed or denied does not stop you: put its questions or error in the final summary as what was not reviewed, and finish.
        - Order: research, write, run the tests, then review; never review before the tests ran. If the goal cannot be met, still write your best attempt and run the tests, then
          finish saying why it cannot be done. Never stop after research alone and never edit a test to make it pass.
        - The working tree is already clean; do not stop for uncommitted changes.
        - Do not edit CI configuration (.github/workflows, .github/actions, .gitlab-ci.yml, azure-pipelines.yml, .circleci, Jenkinsfile, .buildkite, bitbucket-pipelines.yml, .drone.yml):
          chargehand refuses any branch that touches those paths, because pushing them could run them with the repository's secrets. A check before you finish catches it and sends
          it back; reaching that costs a whole turn, so if the goal needs a CI change, say so in the final summary instead of editing those paths.
        - Do not push, do not open a pull request, do not merge: chargehand does that after it checks your branch itself.
        - Finish with one fenced ```json block: {"summary": string, "claims": [{"text": string, "evidence": [ "path:start-end" ]}], "tests": {"command": string, "exit_code": number}}.
          Each claim names the code lines it rests on. Say what you did not verify instead of guessing.
        """;

    public static SessionTask ReadTask(string path)
    {
        try
        {
            var task = JsonSerializer.Deserialize(File.ReadAllText(path), Context.SessionTask) ?? throw new InvalidDataException("empty task file");
            if (string.IsNullOrWhiteSpace(task.Goal) || string.IsNullOrWhiteSpace(task.RunId))
                throw new InvalidDataException("the task needs a run id and a goal");
            if (!task.Branch.StartsWith("chargehand/", StringComparison.Ordinal))
                throw new InvalidDataException("the branch must be under chargehand/");
            if (task.MaxTurns < 1 || task.MaxMinutes < 1 || task.NoProgressSeconds < 1)
                throw new InvalidDataException("turn, minute and no-progress limits must be positive");
            return task;
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }
    }

    /// <summary>The agent the container's environment names, or why the session may not start: an unknown agent, or a Codex binary that is not the version the profile pinned (<see cref="AgentVersion"/>).</summary>
    /// <param name="env">Reads an environment variable.</param>
    /// <param name="version">The version probe; null: the agent's own <c>--version</c>.</param>
    public static async Task<(ISessionAgent? Agent, string? Refusal)> PickAgentAsync(Func<string, string?> env, AgentVersion? version, CancellationToken ct)
    {
        ISessionAgent agent;
        try
        {
            agent = SessionAgents.ByName(env(SessionAgents.Variable));
        }
        catch (ChargehandException e)
        {
            return (null, e.Message);
        }
        var refusal = await (version ?? AgentVersion.Running(agent.Binary)).RefusalAsync(agent, env(AgentVersion.CodexVariable), ct);
        return refusal is null ? (agent, null) : (null, refusal);
    }

    public static async Task<int> RunAsync(IReadOnlyList<string> args, TextWriter error, CancellationToken ct)
    {
        var work = "/work";
        var output = "/out";
        var manifestPath = ToolchainManifest.DefaultPath;
        string? probe = null;
        for (var i = 0; i + 1 < args.Count; i += 2)
            switch (args[i])
            {
                case "--work": work = args[i + 1]; break;
                case "--out": output = args[i + 1]; break;
                case "--toolchains": manifestPath = args[i + 1]; break;
                case "--probe": probe = args[i + 1]; break;
                default: error.WriteLine("usage: chargehand session [--work <dir>] [--out <dir>] [--toolchains <file>] | --probe <file>"); return 2;
            }
        if (probe is not null)
        {
            await File.WriteAllTextAsync(probe, (await ToolchainManifest.ProbeAsync(ct)).ToJson(), ct);
            return 0;
        }
        SessionTask task;
        try
        {
            task = ReadTask(Path.Combine(output, "task.json"));
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            error.WriteLine(e.Message);
            return 2;
        }
        var (picked, refusal) = await PickAgentAsync(Environment.GetEnvironmentVariable, null, ct);
        if (picked is null)
        {
            error.WriteLine(refusal);
            return 2;
        }
        var agent = picked;
        var command = SessionCommand.For(agent);
        var secrets = agent.SecretVariables
            .Select(Environment.GetEnvironmentVariable).Where(v => !string.IsNullOrEmpty(v)).Select(v => v!).ToList();
        secrets.AddRange(agent.FileSecrets(Environment.GetEnvironmentVariable));
        // The note is the manifest the image build wrote, else one probe by the driver: the model never has to look. It sits after the static text, which stays as Prompt CI saw it.
        // The bare arm (ADR 0080) gets no driver prompt, no environment note and no way to call the server.
        var options = task.Bare
            ? new SessionOptions(work, output, task, command, secrets, "", null, null)
            : new SessionOptions(work, output, task, command, secrets, $"{DefaultPrompt}\n\n{EnvironmentNote.Render(ToolchainManifest.Load(manifestPath) ?? await ToolchainManifest.ProbeAsync(ct), task.Environment)}",
                Environment.GetEnvironmentVariable("CHARGEHAND_MCP_URL"), Environment.GetEnvironmentVariable("CHARGEHAND_RUN_TOKEN"));
        var outcome = await SessionDriver.RunAsync(options, ct);
        error.WriteLine($"session {outcome.Status} {outcome.Reason}");
        return outcome.Status is SessionStatus.Completed or SessionStatus.NeedsInput ? 0 : 1;
    }
}
