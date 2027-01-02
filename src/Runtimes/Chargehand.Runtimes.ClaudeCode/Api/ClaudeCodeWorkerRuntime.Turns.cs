using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Research.Api;
using Chargehand.Modules.Sessions.Api;
using Chargehand.Runtimes.ClaudeCode.Core;

namespace Chargehand.Runtimes.ClaudeCode.Api;

public sealed partial class ClaudeCodeWorkerRuntime
{
    /// <summary>
    /// One-shot, no tools, not persisted, in the temp directory. Measured on intake (2.1.195, a small model): the CLI
    /// thinks by default, 80% of the output and 15-19 s of API time per call, and its agent system prompt is a 5.4k-token
    /// cache write that the next call does not read. Without thinking and with a one-line system prompt the call takes
    /// ~4 s at 30% of the cost.
    /// </summary>
    public async Task<string> GenerateAsync(ModelRef? model, string prompt, CancellationToken ct)
    {
        var onFallback = _fallback?.Gate.UseFallback() == true;
        while (true)
        {
            var env = new Dictionary<string, string?>(Env(onFallback)) { ["MAX_THINKING_TOKENS"] = "0" };
            var (exit, stdout, stderr) = await Exec(_binary, Path.GetTempPath(),
                [.. CommonArgs(model, onFallback), "--output-format", "json", "--no-session-persistence", "--tools", "",
                    "--system-prompt", "Follow the instructions in the user message exactly."], prompt, ct, env);
            // A failed call can exit non-zero with its reason only in the stdout result (a gateway's refusal), nothing on stderr.
            var result = ParseResult(stdout);
            var turn = result.ValueKind == JsonValueKind.Object ? TurnResult.Of(result) : null;
            if (turn is not null && Fell(turn, onFallback))
            {
                onFallback = true;
                continue;
            }
            if (turn is null || turn.IsError)
                throw new InvalidOperationException($"claude -p exited {exit}: {(turn is not null ? ErrorText(result) : stderr.Trim())}");
            return result.GetProperty("result").GetString() ?? "";
        }
    }

    /// <summary>Tells the gate what a finished call says: a fallback call's cost or budget refusal, a subscription call's rate limit. True when the call is to run again on the
    /// fallback.</summary>
    private bool Fell(TurnResult turn, bool onFallback)
    {
        if (_fallback is not { Gate: var gate })
            return false;
        if (onFallback)
        {
            gate.Spent(turn.CostUsd);
            if (turn.IsError && GatewayRefusal.IsBudget(turn.Text))
                gate.Refused();
            return false;
        }
        if (!turn.IsError || GatewayRefusal.IsBudget(turn.Text) || !(turn.ApiStatus == 429 || UsageLimit.Matches(turn.Text)))
            return false;
        var now = DateTimeOffset.UtcNow;
        return gate.Limited(GatewayRefusal.ResetsAt(turn.Text, now) is { } at && at > now ? at : now + UsageLimit.DefaultBackoff);
    }

    private static JsonElement ParseResult(string stdout)
    {
        try
        {
            return stdout.Length > 0 ? JsonDocument.Parse(stdout).RootElement : default;
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static string? RunId(NodeSpec spec) => spec.Metadata.TryGetValue(IRunCleanup.RunMetadataKey, out var id) ? id : null;

    private Session Get(string sessionId) =>
        _sessions.TryGetValue(sessionId, out var s) ? s : throw new KeyNotFoundException($"no Claude Code session {sessionId} in this process");

    /// <summary>
    /// Only the profile decides credential and endpoint: an inherited API key would outrank the OAuth token, and an
    /// inherited base URL, auth token or header list would reroute the worker, so the variables this runtime does not set are removed.
    /// With the CLI login none is set, so an inherited one cannot switch the worker to another account.
    /// On the fallback the key goes to its own endpoint without the subscription's headers, which carry the subscription's gateway key.
    /// </summary>
    private Dictionary<string, string?> Env(bool onFallback, string? runId = null) => onFallback && _fallback is { } f
        ? new Dictionary<string, string?>
        {
            ["ANTHROPIC_API_KEY"] = f.Gate.ApiIgnored && f.IgnoreKey is { } ignoreKey ? ignoreKey : f.Key,
            ["CLAUDE_CODE_OAUTH_TOKEN"] = null,
            ["ANTHROPIC_AUTH_TOKEN"] = null,
            ["ANTHROPIC_BASE_URL"] = f.BaseUrl?.ToString().TrimEnd('/'),
            ["ANTHROPIC_CUSTOM_HEADERS"] = WithRunHeader(null, f.BaseUrl is null ? null : runId),
        }
        : new Dictionary<string, string?>
        {
            ["ANTHROPIC_API_KEY"] = _credential.Subscription ? null : _credential.Secret,
            ["CLAUDE_CODE_OAUTH_TOKEN"] = _credential.Subscription ? _credential.Secret : null,
            ["ANTHROPIC_AUTH_TOKEN"] = null,
            ["ANTHROPIC_BASE_URL"] = _baseUrl?.ToString().TrimEnd('/'),
            ["ANTHROPIC_CUSTOM_HEADERS"] = WithRunHeader(_customHeaders, _baseUrl is null ? null : runId),
        };

    /// <summary>The header a gateway logs to tie a call to the run that made it (<c>x-chargehand-run</c>, read from Bifrost's <c>logging_headers</c>): the run's id only, never a credential.
    /// Added to the subscription's header lines, or alone on the fallback, where those lines are withheld. Only toward a gateway (a base URL): Anthropic direct gets no header. No run id, no header.</summary>
    internal const string RunHeader = "x-chargehand-run";

    internal static string? WithRunHeader(string? headers, string? runId)
    {
        if (string.IsNullOrWhiteSpace(runId) || runId.Any(c => c is '\r' or '\n' or ':'))
            return headers;
        var line = $"{RunHeader}: {runId}";
        return string.IsNullOrEmpty(headers) ? line : $"{headers}\n{line}";
    }

    /// <summary>
    /// <c>--bare</c> keeps the owner's hooks, plugins, CLAUDE.md, auto-memory and keychain out of the worker (the
    /// ADR 0003 isolation); with a subscription, no setting sources keeps the owner's hooks and plugins out. The
    /// prompt goes on stdin because the tool flags are variadic. A null model omits <c>--model</c>: the CLI's own
    /// default (ADR 0026).
    /// </summary>
    private List<string> CommonArgs(ModelRef? model, bool onFallback)
    {
        List<string> args = ["-p", .. _credential.Subscription && !onFallback ? ["--setting-sources", ""] : new[] { "--bare" }, "--strict-mcp-config"];
        if (model is not null)
        {
            args.AddRange(["--model", _prefixProvider ? $"{model.ProviderId}/{model.ModelId}" : model.ModelId]);
            if (model.Variant is { } effort)
                args.AddRange(["--effort", effort]);
        }
        return args;
    }

    private Task Start(Session s, string prompt, bool compact, bool? onFallback = null, int waited = 0)
    {
        var fallback = onFallback ?? _fallback?.Gate.UseFallback() == true;
        var (args, configDir) = TurnArgs(s, fallback);
        s.Interrupted = false;
        s.Result = null;
        s.OnFallback = fallback;
        Process p;
        try
        {
            p = StartWithRetry(() => Process.Start(Psi(_binary, s.Spec.Directory, args, Env(fallback, RunId(s.Spec)))));
        }
        catch
        {
            RemoveConfigDir(configDir);
            throw;
        }
        s.Process = p;
        return Task.Run(() => RunTurnAsync(s, p, prompt, compact, fallback, configDir, waited));
    }

    private (List<string> Args, string? ConfigDir) TurnArgs(Session s, bool fallback)
    {
        List<string> args = [.. CommonArgs(s.Spec.Model, fallback), "--output-format", "stream-json", "--verbose", "--exclude-dynamic-system-prompt-sections"];
        lock (s)
        {
            args.AddRange(s.Started ? ["--resume", s.Id] : ["--session-id", s.Id]);
            s.Started = true;
            if (s.Instructions.Count > 0)
                args.AddRange(["--append-system-prompt", string.Join("\n\n", s.Instructions.Values)]);
        }
        var (tools, allowedTools, disallowedTools) = Permissions(s.Spec.Permissions);
        IReadOnlyList<string> allowed = allowedTools, disallowed = disallowedTools;
        string? configDir = null;
        if (s.Spec.Services is { Count: > 0 } grants)
        {
            // --mcp-config takes a list, so it goes before another flag; --strict-mcp-config (in CommonArgs) keeps every other server out.
            var (json, granted, hidden) = ServiceConfig(grants);
            configDir = WriteConfig(json);
            args.AddRange(["--mcp-config", Path.Combine(configDir, ConfigFile)]);
            allowed = [.. allowed, .. granted];
            disallowed = [.. disallowed, .. hidden];
        }
        args.AddRange(["--permission-mode", "dontAsk", "--tools", string.Join(",", tools)]);
        if (allowed.Count > 0)
            args.AddRange(["--allowedTools", .. allowed]);
        if (disallowed.Count > 0)
            args.AddRange(["--disallowedTools", .. disallowed]);
        return (args, configDir);
    }

    private async Task RunTurnAsync(Session s, Process p, string prompt, bool compact, bool fallback, string? configDir, int waited)
    {
        try
        {
            await p.StandardInput.WriteAsync(prompt);
            p.StandardInput.Close();
            var stderr = p.StandardError.ReadToEndAsync();
            var sawResult = false;
            while (await p.StandardOutput.ReadLineAsync() is { } line)
                if (line.StartsWith('{'))
                {
                    using var doc = JsonDocument.Parse(line);
                    lock (s)
                        sawResult |= Apply(s, doc.RootElement, compact);
                }
            await p.WaitForExitAsync();
            lock (s)
                if (!sawResult && !compact)
                    s.Messages.Add(Idle(s.Interrupted ? IdleOutcome.Interrupted : IdleOutcome.Failed,
                        !s.Interrupted && p.ExitCode == WorkerKill.ExitCode
                            ? WorkerKill.Describe(WorkerKill.Memory())
                            : Redact($"claude exited {p.ExitCode}: {stderr.Result.Trim()}", s)));
            s.Process = null;
            p.Dispose();
        }
        finally
        {
            RemoveConfigDir(configDir);
        }
        if (compact || s.Interrupted || s.Result is not { } turn)
            return;
        if (Fell(turn, fallback))
            await Again(s, prompt);
        else if (!fallback && QuotaWait.Delay(turn.IsError, turn.Text, turn.ApiStatus, DateTimeOffset.UtcNow, waited, QuotaWaitLimit) is { } delay)
            await WaitThenAgain(s, prompt, delay, waited);
    }

    /// <summary>The subscription's limit ended the turn and no fallback took it (ADR 0096): sleeps to the reset, then runs the same prompt again resuming the session. The failed turn's
    /// <c>Idle</c> stays until then, so an interrupt during the sleep ends the turn as interrupted.</summary>
    private async Task WaitThenAgain(Session s, string prompt, TimeSpan delay, int waited)
    {
        using var waiting = new CancellationTokenSource();
        s.Waiting = waiting;
        try
        {
            if (s.Interrupted)
                waiting.Cancel();
            await Sleep(delay, waiting.Token);
        }
        catch (OperationCanceledException)
        {
            // Interrupted: the check below ends the turn.
        }
        finally
        {
            s.Waiting = null;
        }
        if (StopOrDropIdle(s))
            return;
        await Start(s, prompt, compact: false, waited: waited + 1);
    }

    /// <summary>Drops the trailing idle of a waited turn; when an interrupt ended the wait, adds the turn's Interrupted idle and returns true.</summary>
    private static bool StopOrDropIdle(Session s)
    {
        lock (s)
        {
            DropTrailingIdle(s);
            if (!s.Interrupted)
                return false;
            s.Messages.Add(Idle(IdleOutcome.Interrupted, null));
            return true;
        }
    }

    private static void DropTrailingIdle(Session s)
    {
        lock (s)
            if (s.Messages.FindLastIndex(m => m.Kind == WorkerMessageKind.Idle) is var i and >= 0 && i == s.Messages.Count - 1)
                s.Messages.RemoveAt(i);
    }

    /// <summary>The longest one quota wait (ADR 0096); zero turns waiting off.</summary>
    internal TimeSpan QuotaWaitLimit { get; set; } = QuotaWait.Longest;

    /// <summary>How a quota wait sleeps; a test replaces it.</summary>
    internal Func<TimeSpan, CancellationToken, Task> Sleep { get; set; } = Task.Delay;

    /// <summary>The subscription's limit ended the turn: its failure is dropped and the same prompt runs on the fallback, resuming the session the failed turn left.</summary>
    private Task Again(Session s, string prompt)
    {
        DropTrailingIdle(s);
        return Start(s, prompt, compact: false, onFallback: true);
    }
}
