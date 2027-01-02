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
    /// The <c>--mcp-config</c> content for the granted servers, and the tool lists for the CLI: the granted tools to allow
    /// (<c>dontAsk</c> refuses any MCP tool not named, 2.1.283) and the server's other tools to disallow, which the CLI would
    /// otherwise still list and send to the model (about 50 tokens each). <c>--tools</c> does not touch MCP tools.
    /// The JSON holds the resolved secrets: it goes to a private file, never to a command line or a log.
    /// </summary>
    internal static (string Json, IReadOnlyList<string> Allowed, IReadOnlyList<string> Disallowed) ServiceConfig(IReadOnlyList<ServiceGrant> grants)
    {
        var servers = grants.ToDictionary(g => g.Server, g => McpServerOf(g.Transport));
        return (JsonSerializer.Serialize(new McpConfig(servers), ClaudeCodeJsonContext.Default.McpConfig),
            [.. grants.SelectMany(g => g.Tools.Select(t => ToolName(g.Server, t)))],
            [.. grants.SelectMany(g => (g.Hidden ?? []).Select(t => ToolName(g.Server, t)))]);
    }

    private static McpServer McpServerOf(ServiceTransport transport) => transport switch
    {
        HttpServiceTransport http => new McpServer(
            Type: http.Protocol == HttpServiceProtocol.Sse ? "sse" : "http",
            Url: http.Url.AbsoluteUri,
            Headers: http.Headers.Count > 0 ? http.Headers.ToDictionary(k => k.Key, k => k.Value) : null),
        StdioServiceTransport stdio => new McpServer(
            Command: stdio.Command[0],
            Args: stdio.Command.Skip(1).ToList(),
            Env: stdio.Env.Count > 0 ? stdio.Env.ToDictionary(k => k.Key, k => k.Value) : null),
        _ => throw new NotSupportedException($"no Claude Code config for {transport.GetType().Name}"),
    };

    /// <summary><c>mcp__server__tool</c>, each part with what the CLI would not keep replaced by "_" (2.1.283: a tool <c>echo.fact</c> is listed
    /// as <c>echo_fact</c>). Profile server names are already letters, digits and hyphens.</summary>
    private static string ToolName(string server, string tool) => $"mcp__{Spell(server)}__{Spell(tool)}";

    private static string Spell(string name) => string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_'));

    /// <summary>A fresh directory only the runtime's user can enter, holding the config file only that user can read.</summary>
    private string WriteConfig(string json)
    {
        var dir = Path.Combine(ConfigRoot, ConfigDirPrefix + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(dir);
        else
            Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var file = new FileStream(Path.Combine(dir, ConfigFile), options);
            file.Write(Encoding.UTF8.GetBytes(json));
            return dir;
        }
        catch
        {
            RemoveConfigDir(dir);
            throw;
        }
    }

    /// <summary>Best effort: a directory that cannot be removed now is swept on a later connect.</summary>
    private static void RemoveConfigDir(string? dir)
    {
        if (dir is null)
            return;
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
    private static readonly Dictionary<string, string[]> ToolsByAction = new()
    {
        ["read"] = ["Read"],
        ["glob"] = ["Glob"],
        ["grep"] = ["Grep"],
        ["edit"] = ["Edit", "Write", "NotebookEdit"],
        ["shell"] = ["Bash"],
        ["webfetch"] = ["WebFetch"],
        ["websearch"] = ["WebSearch"],
        ["question"] = ["AskUserQuestion"],
        ["subagent"] = ["Agent"],
        ["todowrite"] = ["TodoWrite"],
        ["skill"] = ["Skill"],
    };

    private static readonly HashSet<string> PathTools = ["Read", "Glob", "Grep", "Edit", "Write", "NotebookEdit"];

    /// <summary>
    /// Translates preset rules (last match wins) to Claude Code's tool catalog and allow/deny lists (deny wins).
    /// A tool whose rules end in a whole-action deny with no allowed pattern is left out of the catalog. Actions with
    /// no Claude Code tool (external_directory) are dropped: dontAsk already denies paths outside the directory.
    /// ponytail: a specific allow inside an earlier specific deny (read *.env.* deny, then *.env.example allow) stays
    /// denied, because deny wins; this fails closed. Split the deny pattern if such an exception matters.
    /// </summary>
    internal static (IReadOnlyList<string> Tools, IReadOnlyList<string> Allowed, IReadOnlyList<string> Disallowed) Permissions(IReadOnlyList<PermissionRule> rules)
    {
        var state = ToolsByAction.Values.SelectMany(t => t).Distinct().ToDictionary(t => t, _ => new ToolRuleState());
        foreach (var rule in rules)
            ApplyPermissionRule(state, rule);
        var catalog = state.Where(kv => kv.Value.All || kv.Value.Allow.Count > 0).Select(kv => kv.Key).ToList();
        var allowed = state.SelectMany(kv => kv.Value.All ? [kv.Key] : kv.Value.Allow.Select(p => $"{kv.Key}({p})")).ToList();
        var disallowed = state.Where(kv => catalog.Contains(kv.Key)).SelectMany(kv => kv.Value.Deny.Select(p => $"{kv.Key}({p})")).ToList();
        return (catalog, allowed, disallowed);
    }

    private sealed class ToolRuleState
    {
        public bool All { get; set; }
        public List<string> Allow { get; } = [];
        public List<string> Deny { get; } = [];
    }

    private static void ApplyPermissionRule(Dictionary<string, ToolRuleState> state, PermissionRule rule)
    {
        IReadOnlyList<string> tools = rule.Action == "*" ? state.Keys.ToArray() : ToolsByAction.GetValueOrDefault(rule.Action) ?? [];
        foreach (var tool in tools)
            ApplyPermission(state[tool], tool, rule);
    }

    private static void ApplyPermission(ToolRuleState t, string tool, PermissionRule rule)
    {
        if (rule.Resource == "*")
        {
            t.All = rule.Effect == PermissionEffect.Allow;
            t.Allow.Clear();
            t.Deny.Clear();
            return;
        }
        var pattern = PathTools.Contains(tool) && !rule.Resource.Contains('/') ? "**/" + rule.Resource : rule.Resource;
        // Ask never reaches anyone in print mode, so it is a deny.
        var (add, remove) = rule.Effect == PermissionEffect.Allow ? (t.Allow, t.Deny) : (t.Deny, t.Allow);
        remove.Remove(pattern);
        if (!(rule.Effect == PermissionEffect.Allow && t.All))
            add.Add(pattern);
    }

    /// <summary>Splits unified diff output into files.</summary>
    internal static IReadOnlyList<FileDiff> ParseDiff(string diff)
    {
        var files = new List<FileDiff>();
        foreach (var chunk in ("\n" + diff).Split("\ndiff --git ", StringSplitOptions.RemoveEmptyEntries))
            if (ParseDiffChunk(chunk) is { } file)
                files.Add(file);
        return files;
    }

    private static FileDiff? ParseDiffChunk(string chunk)
    {
        string? from = null, to = null;
        int add = 0, del = 0;
        foreach (var line in chunk.Split('\n'))
            if (to is null && line.StartsWith("--- ", StringComparison.Ordinal))
                from = line[4..];
            else if (to is null && line.StartsWith("+++ ", StringComparison.Ordinal))
                to = line[4..];
            else if (to is null)
                continue;
            else if (line.StartsWith('+'))
                add++;
            else if (line.StartsWith('-'))
                del++;
        if (from is null || to is null)
            return null;
        var status = from == "/dev/null" ? "added" : to == "/dev/null" ? "deleted" : "modified";
        var path = status == "deleted" ? from : to;
        return new FileDiff(path[(path.IndexOf('/') + 1)..], "diff --git " + chunk.TrimEnd('\n') + "\n", add, del, status);
    }

    private static ProcessStartInfo Psi(string file, string directory, IEnumerable<string> args, IReadOnlyDictionary<string, string?>? env)
    {
        var psi = new ProcessStartInfo(file)
        {
            WorkingDirectory = directory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        foreach (var (k, v) in env ?? new Dictionary<string, string?>())
            if (v is null)
                psi.Environment.Remove(k);
            else
                psi.Environment[k] = v;
        return psi;
    }

    /// <summary>
    /// Starts a process, retrying ETXTBSY ("Text file busy"): Linux refuses to exec a file while any process still holds it open
    /// for writing, and a concurrent fork inherits that descriptor until its own exec. A CLI being replaced by an update hits
    /// the same window. Bounded: five tries, 50 ms apart.
    /// </summary>
    internal static Process StartWithRetry(Func<Process?> start)
    {
        const int textFileBusy = 26, tries = 5;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return start() ?? throw new InvalidOperationException("could not start process");
            }
            catch (Win32Exception e) when (e.NativeErrorCode == textFileBusy && attempt < tries)
            {
                Thread.Sleep(50);
            }
        }
    }

    private static async Task<(int Exit, string Stdout, string Stderr)> Exec(string file, string directory, IEnumerable<string> args, string? stdin, CancellationToken ct,
        IReadOnlyDictionary<string, string?>? env = null)
    {
        using var p = StartWithRetry(() => Process.Start(Psi(file, directory, args, env)));
        await p.StandardInput.WriteAsync(stdin);
        p.StandardInput.Close();
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            p.Kill(entireProcessTree: true);
            throw;
        }
        return (p.ExitCode, await stdout, await stderr);
    }
}
