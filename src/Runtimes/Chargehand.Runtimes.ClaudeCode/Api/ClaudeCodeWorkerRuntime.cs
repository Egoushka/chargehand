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

/// <summary>
/// IWorkerRuntime over the Claude Code CLI in print mode (ADR 0020): one <c>claude -p</c> process per turn, the first
/// with <c>--session-id</c>, later ones with <c>--resume</c>. Sessions live in this process; the CLI persists the
/// transcript. Create with <see cref="ConnectAsync"/>, which pins the version.
/// Two credentials: an API key (billed per token, <c>--bare</c>) or a subscription OAuth token from
/// <c>claude setup-token</c> (the owner's plan limits, no per-token bill); with neither, the CLI's own login.
/// <c>--bare</c> ignores OAuth and the keychain, so the subscription and login modes isolate with
/// <c>--setting-sources ""</c> instead.
/// With a <see cref="ClaudeCodeFallback"/> (issue #632) a subscription turn that ends on the subscription's rate limit runs again on the fallback key, and turns go on
/// the fallback while the subscription stays limited and <see cref="ApiFallback"/> allows it; the first turn after the reset goes on the subscription again.
/// Granted services (ADR 0034) reach the worker as a private <c>--mcp-config</c> file, written per turn and removed when
/// the process exits, with <c>--allowedTools</c> naming exactly the granted tools.
/// </summary>
public sealed partial class ClaudeCodeWorkerRuntime : IWorkerRuntime, IServiceHealth
{
    public string Credential => _credential.Subscription ? "subscription" : "api_key";

    public string? UsageProvider => "claude";

    /// <summary>Prefix of the per-turn directories that hold the MCP config, which carries resolved secrets.</summary>
    private const string ConfigDirPrefix = "chargehand-mcp-";
    private const string ConfigFile = "mcp.json";

    private readonly string _binary;
    private readonly ClaudeCodeCredential _credential;
    private readonly Uri? _baseUrl;
    private readonly string? _customHeaders;
    private readonly ClaudeCodeFallback? _fallback;
    private readonly bool _prefixProvider;
    private readonly IReadOnlyList<string> _redactions;
    private readonly ConcurrentDictionary<string, Session> _sessions = new();

    internal ClaudeCodeWorkerRuntime(string binary, ClaudeCodeCredential credential, string version, Uri? baseUrl = null, string? customHeaders = null, ClaudeCodeFallback? fallback = null, bool prefixProvider = false)
    {
        (_binary, _credential, _baseUrl, _customHeaders, _fallback, _prefixProvider) = (binary, credential, baseUrl, customHeaders, credential.Subscription ? fallback : null, prefixProvider);
        _redactions = [.. (credential.Secret is { } key ? [key] : Array.Empty<string>()).Concat(ClaudeCodeSettings.HeaderValues(customHeaders ?? "")).Where(v => v.Length >= 4)
            .Distinct(StringComparer.Ordinal).OrderByDescending(v => v.Length)];
        Version = $"claude-code/{version}";
    }

    public string Version { get; }

    /// <summary>A runtime of its own over the same CLI and pin but another credential and endpoint (an account's, ADR 0053): its own sessions, and no sight of this one's key.
    /// <paramref name="customHeaders"/> are the gateway's header lines (<c>Name: value</c>). <paramref name="prefixProvider"/> sends a model as <c>provider/model</c> instead of the model id alone,
    /// for a gateway that routes by the provider segment (ADR 0093).</summary>
    public ClaudeCodeWorkerRuntime WithCredential(ClaudeCodeCredential credential, Uri? baseUrl, string? customHeaders = null, bool prefixProvider = false) =>
        new(_binary, credential, Version["claude-code/".Length..], baseUrl, customHeaders, prefixProvider: prefixProvider) { ConfigRoot = ConfigRoot };

    /// <summary>Where the per-turn MCP config directories go: the system temp directory, never a session's checkout.</summary>
    internal string ConfigRoot { get; set; } = Path.GetTempPath();

    /// <summary>Refuses a CLI whose version differs from the pinned one, or for a <c>&gt;=</c> pin is older or of another major. <c>claude --version</c> prints "2.1.283 (Claude Code)".</summary>
    public static async Task<ClaudeCodeWorkerRuntime> ConnectAsync(string binary, string pinnedVersion, ClaudeCodeCredential credential, CancellationToken ct,
        Uri? baseUrl = null, string? customHeaders = null, ClaudeCodeFallback? fallback = null)
    {
        (int Exit, string Stdout, string Stderr) run;
        try
        {
            run = await Exec(binary, Path.GetTempPath(), ["--version"], null, ct);
        }
        catch (Win32Exception e)
        {
            throw new ChargehandException(ErrorCode.RuntimeUnavailable, $"cannot start {binary}: {e.Message}", "Install Claude Code, or set claude_code.binary in the profile.");
        }
        var version = run.Stdout.Split(' ', 2)[0].Trim();
        if (run.Exit != 0)
            throw new ChargehandException(ErrorCode.RuntimeUnavailable, $"{binary} --version exited {run.Exit}: {run.Stderr.Trim()}",
                $"Run {binary} --version by hand and fix what it reports.");
        if (!Satisfies(version, pinnedVersion))
            throw new ChargehandException(ErrorCode.RuntimeVersionMismatch, $"Claude Code CLI is {version}; this adapter is pinned to {pinnedVersion}.",
                $"Install Claude Code {pinnedVersion}, or change claude_code.version in the profile.");
        var runtime = new ClaudeCodeWorkerRuntime(binary, credential, version, baseUrl, customHeaders, fallback);
        // The CLI login fails only on the first model call otherwise; `auth status` exits 1 when signed out, no call made.
        if (credential.Secret is null && (await Exec(binary, Path.GetTempPath(), ["auth", "status"], null, ct, runtime.Env(false))).Exit != 0)
            throw new ChargehandException(ErrorCode.RuntimeUnavailable, $"{binary} is not signed in and no Claude Code credential is set",
                $"Run {binary} and sign in, or set CLAUDE_CODE_OAUTH_TOKEN (from claude setup-token) or ANTHROPIC_API_KEY.");
        SweepStaleConfigs(runtime.ConfigRoot, TimeSpan.FromDays(1));
        return runtime;
    }

    /// <summary>An exact pin matches only itself; <c>&gt;=X.Y.Z</c> matches X.Y.Z and newer versions of major X.</summary>
    internal static bool Satisfies(string version, string pin)
    {
        if (!pin.StartsWith(">=", StringComparison.Ordinal))
            return version == pin;
        return System.Version.TryParse(pin[2..], out var minimum) && System.Version.TryParse(version, out var actual)
            && actual.Major == minimum.Major && actual >= minimum;
    }

    /// <summary>
    /// Removes config directories a crash left behind (the process died between writing the file and the turn ending). A turn lasts
    /// minutes, so a directory a day old is nobody's. Best effort: what cannot be removed stays for the next connect.
    /// </summary>
    internal static void SweepStaleConfigs(string root, TimeSpan olderThan)
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root, ConfigDirPrefix + "*"))
                if (Directory.GetLastWriteTimeUtc(dir) < DateTime.UtcNow - olderThan)
                    RemoveConfigDir(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // An unreadable temp directory is not a reason to refuse to connect.
        }
    }

    public async Task<WorkerSession> CreateAsync(NodeSpec spec, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString();
        var (exit, head, _) = await Exec("git", spec.Directory, ["rev-parse", "HEAD"], null, ct);
        _sessions[id] = new Session(id, spec, exit == 0 ? head.Trim() : null) { Redactions = _redactions };
        return new WorkerSession(id, spec.Directory);
    }

    public Task SetInstructionAsync(string sessionId, string key, string value, CancellationToken ct)
    {
        var s = Get(sessionId);
        lock (s)
        {
            if (s.Started)
                throw new InvalidOperationException("instruction entries are fixed once the session's first prompt is sent");
            s.Instructions[key] = value;
        }
        return Task.CompletedTask;
    }

    public async Task SubmitAsync(string sessionId, string text, CancellationToken ct)
    {
        var s = Get(sessionId);
        if (s.Turn is { IsCompleted: false })
            throw new InvalidOperationException($"session {sessionId} is busy");
        if (s.CompactPending)
        {
            s.CompactPending = false;
            await (s.Turn = Start(s, "/compact", compact: true));
        }
        lock (s)
            s.Messages.Add(new WorkerMessage($"user_{Guid.NewGuid():N}", WorkerMessageKind.User, DateTimeOffset.UtcNow, text, null));
        s.Turn = Start(s, text, compact: false);
    }

    public async Task<IdleOutcome> AwaitIdleAsync(string sessionId, CancellationToken ct)
    {
        var s = Get(sessionId);
        if (s.Turn is { } turn)
            await turn.WaitAsync(ct);
        lock (s)
            return s.Messages.LastOrDefault(m => m.Kind == WorkerMessageKind.Idle)?.Outcome ?? IdleOutcome.Failed;
    }

    public async Task InterruptAsync(string sessionId, CancellationToken ct)
    {
        var s = Get(sessionId);
        s.Interrupted = true;
        try
        {
            s.Waiting?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The wait just ended.
        }
        try
        {
            s.Process?.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
        if (s.Turn is { } turn)
            await turn.WaitAsync(ct);
    }

    /// <summary>Newest first, like the OpenCode adapter.</summary>
    public Task<IReadOnlyList<WorkerMessage>> ReadMessagesAsync(string sessionId, CancellationToken ct)
    {
        var s = Get(sessionId);
        lock (s)
            return Task.FromResult<IReadOnlyList<WorkerMessage>>(Enumerable.Reverse(s.Messages).ToList());
    }

    /// <summary>What the CLI's <c>init</c> event said about the granted servers, latest turn included; see <see cref="IServiceHealth"/>.</summary>
    public IReadOnlyDictionary<string, string> UnavailableServices(string sessionId)
    {
        var s = Get(sessionId);
        lock (s)
            return new Dictionary<string, string>(s.UnavailableServices);
    }

    /// <summary>Always empty: the CLI runs in <c>dontAsk</c> mode, where anything not allowed is denied without asking.</summary>
    public Task<IReadOnlyList<PermissionRequest>> PendingPermissionsAsync(string sessionId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PermissionRequest>>([]);

    public Task AnswerPermissionAsync(string sessionId, string requestId, PermissionDecision decision, string? message, CancellationToken ct) =>
        throw new InvalidOperationException("Claude Code runs in dontAsk mode and never has a pending permission request");

    /// <summary>
    /// Supports only a fork before the first user message (the one WorkerNode makes): a fresh session with the same
    /// spec and instruction entries. The prompt cache is keyed by content, so it still reads the sibling's prefix.
    /// </summary>
    public Task<WorkerSession> ForkAsync(string sessionId, string? beforeMessageId, CancellationToken ct)
    {
        var source = Get(sessionId);
        Session fork;
        lock (source)
        {
            if (beforeMessageId is null || source.Messages.FirstOrDefault(m => m.Kind == WorkerMessageKind.User)?.Id != beforeMessageId)
                throw new NotSupportedException("Claude Code forks only before a session's first user message");
            fork = new Session(Guid.NewGuid().ToString(), source.Spec, source.BaseCommit) { Redactions = source.Redactions };
            foreach (var (k, v) in source.Instructions)
                fork.Instructions[k] = v;
        }
        _sessions[fork.Id] = fork;
        return Task.FromResult(new WorkerSession(fork.Id, fork.Spec.Directory));
    }

    /// <summary>A print-mode session cannot be compacted mid-turn; <c>/compact</c> runs before the next prompt.</summary>
    public Task CompactAsync(string sessionId, CancellationToken ct)
    {
        Get(sessionId).CompactPending = true;
        return Task.CompletedTask;
    }

    /// <summary>Working tree against the commit at session creation, untracked files included; empty outside git.</summary>
    public async Task<IReadOnlyList<FileDiff>> DiffAsync(string sessionId, CancellationToken ct)
    {
        var s = Get(sessionId);
        if (s.BaseCommit is null)
            return [];
        var dir = s.Spec.Directory;
        var patches = new StringBuilder((await Exec("git", dir, ["-c", "core.quotepath=off", "diff", "--no-color", "--no-ext-diff", s.BaseCommit], null, ct)).Stdout);
        foreach (var file in (await Exec("git", dir, ["-c", "core.quotepath=off", "ls-files", "--others", "--exclude-standard"], null, ct)).Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            patches.Append((await Exec("git", dir, ["diff", "--no-color", "--no-index", "--", "/dev/null", file], null, ct)).Stdout);
        return ParseDiff(patches.ToString());
    }

    internal sealed class Session(string id, NodeSpec spec, string? baseCommit)
    {
        public string Id { get; } = id;
        public NodeSpec Spec { get; } = spec;
        public string? BaseCommit { get; } = baseCommit;
        /// <summary>The runtime's own key and header values, kept out of text the CLI printed.</summary>
        public IReadOnlyList<string> Redactions { get; init; } = [];
        /// <summary>Ordered by first set; sent as the appended system prompt on every turn so the prefix stays cached.</summary>
        public Dictionary<string, string> Instructions { get; } = [];
        /// <summary>Oldest first. Guarded by a lock on the session.</summary>
        public List<WorkerMessage> Messages { get; } = [];
        public bool Started { get; set; }
        public volatile bool Interrupted;
        /// <summary>Set while the turn sleeps to a quota reset (ADR 0096); an interrupt cancels it.</summary>
        public volatile CancellationTokenSource? Waiting;
        public volatile bool CompactPending;
        /// <summary>The subscription's windows as the last <c>rate_limit_event</c> left them (ADR 0098); null until one arrives. Guarded by a lock on the session.</summary>
        public SubscriptionUsage? Subscription { get; set; }
        /// <summary>Whether the turn in flight runs on the fallback API key, whose calls the subscription's windows do not describe.</summary>
        public volatile bool OnFallback;
        /// <summary>Granted servers the CLI reported as not connected, by name. Guarded by a lock on the session.</summary>
        public Dictionary<string, string> UnavailableServices { get; } = [];
        public Task? Turn { get; set; }
        public Process? Process { get; set; }
        /// <summary>The last turn's result event, for the fallback; null until one arrives.</summary>
        public TurnResult? Result { get; set; }
    }

    /// <summary>What a result event says about the call: failed or not, its <c>api_error_status</c>, its text and what it cost.</summary>
    internal sealed record TurnResult(bool IsError, int? ApiStatus, string? Text, decimal CostUsd)
    {
        public static TurnResult Of(JsonElement e) => new(
            e.TryGetProperty("is_error", out var err) && err.ValueKind == JsonValueKind.True,
            e.TryGetProperty("api_error_status", out var st) && st.ValueKind == JsonValueKind.Number && st.TryGetInt32(out var code) ? code : null,
            e.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null,
            e.TryGetProperty("total_cost_usd", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDecimal() : 0);
    }
}

/// <summary>The fallback of a subscription runtime (issue #632): the per-token <paramref name="Key"/>, the endpoint it goes to (null: Anthropic), and the gate that says when.</summary>
public sealed record ClaudeCodeFallback(string Key, Uri? BaseUrl, ApiFallback Gate, string? IgnoreKey = null)
{
    public override string ToString() => $"ClaudeCodeFallback {{ BaseUrl = {BaseUrl} }}";
}

/// <param name="Subscription">True: <paramref name="Secret"/> is a <c>claude setup-token</c> OAuth token; false: an API key.</param>
public sealed record ClaudeCodeCredential(string? Secret, bool Subscription)
{
    /// <summary>No secret: the CLI's own signed-in login (what <c>/login</c> stored), in subscription mode.</summary>
    public static readonly ClaudeCodeCredential CliLogin = new(null, Subscription: true);

    public override string ToString() => $"ClaudeCodeCredential {{ Subscription = {Subscription} }}";
}
