using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Chargehand.Onboarding;

/// <summary>What a bundle reads from the machine; a test supplies its own.</summary>
public interface IReportHost
{
    string ToolVersion { get; }

    string Os { get; }

    string Architecture { get; }

    string DotnetVersion { get; }

    RedactionContext Redaction { get; }

    /// <summary>The first line of <c>&lt;binary&gt; --version</c>, or null when the binary is not on PATH or does not answer.</summary>
    Task<string?> BinaryVersionAsync(string binary, CancellationToken ct);

    /// <summary>The value of a variable; the bundle prints only whether it is set.</summary>
    string? EnvironmentVariable(string name);

    string? ReadFile(string path);
}

/// <summary>
/// The text <c>chargehand report</c> writes: versions, the doctor's checks, the profile with its secret names and private
/// values removed, and the shape of the last run (nodes, models, tokens, outcome). Request text, prompts, claims and file
/// contents never enter it; every line passes <see cref="BundleRedactor"/> before it is returned.
/// </summary>
public static class SupportBundle
{
    private static readonly string[] Binaries = ["claude", "opencode", "codex", "git", "docker", "node"];
    internal static readonly string[] Variables = ["ANTHROPIC_API_KEY", "CLAUDE_CODE_OAUTH_TOKEN", "OPENAI_API_KEY", "OPENROUTER_API_KEY", "GEMINI_API_KEY", "GITHUB_TOKEN", "CHARGEHAND_PROFILE", "CHARGEHAND_RUNTIME"];

    public static async Task<string> BuildAsync(string profilePath, string? runLogPath, IReadOnlyList<CheckResult> doctor, IReportHost host, RedactionContext context, CancellationToken ct)
    {
        var text = new StringBuilder();
        text.AppendLine("<!-- chargehand report: made by `chargehand report`; identifying values are replaced. Read it before you post it. -->");
        text.AppendLine("## Versions");
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- chargehand {host.ToolVersion}"));
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- os {host.Os} {host.Architecture}"));
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- dotnet {host.DotnetVersion}"));
        foreach (var binary in Binaries)
        {
            var version = await host.BinaryVersionAsync(binary, ct) ?? "not found";
            text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- {binary} {version}"));
        }
        text.AppendLine();
        text.AppendLine("## Credentials in the environment (set or not; values are never read into this file)");
        foreach (var name in Variables)
            text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- {name} {(string.IsNullOrEmpty(host.EnvironmentVariable(name)) ? "is not set" : "is set")}"));
        text.AppendLine();
        text.AppendLine("## chargehand doctor");
        text.AppendLine("```");
        foreach (var result in doctor)
            text.AppendLine(Doctor.Format(result));
        text.AppendLine("```");
        text.AppendLine();
        text.AppendLine("## Profile");
        text.AppendLine("```json");
        var (profileText, hidden) = ProfileView(host.ReadFile(profilePath));
        text.AppendLine(profileText);
        text.AppendLine("```");
        text.AppendLine();
        text.AppendLine("## Last run");
        text.AppendLine("```json");
        text.AppendLine(LastRun(runLogPath is null ? null : host.ReadFile(runLogPath)));
        text.AppendLine("```");
        return Mask(text.ToString(), hidden, context);
    }

    /// <summary>The comma-separated terms <c>CHARGEHAND_REPORT_REDACT</c> names: a project or company name to hide in every report and doctor output.</summary>
    internal static IReadOnlyList<string> ConfiguredTerms(IReportHost host) =>
        (host.EnvironmentVariable("CHARGEHAND_REPORT_REDACT") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Hides the profile's secret values in <paramref name="body"/>, then applies the redaction rules. The one path both the report and doctor print through.</summary>
    internal static string Mask(string body, IReadOnlyList<string> hidden, RedactionContext context)
    {
        foreach (var value in hidden.Where(h => h.Length >= 3).OrderByDescending(h => h.Length))
        {
            // A secret item name also shows as the environment variable doctor suggests (acme-key -> ACME_KEY): hide both forms before any other rule runs.
            foreach (var form in new[] { value, value.Replace('-', '_').ToUpperInvariant() })
                body = body.Replace(form, "<hidden>", StringComparison.OrdinalIgnoreCase);
        }
        return BundleRedactor.Text(body, context with { Terms = [.. hidden.OrderByDescending(h => h.Length), .. context.Terms] });
    }

    /// <summary>The profile as JSON with every secret item name, name and namespace replaced; the field names stay so a reader sees what is configured.</summary>
    public static string ProfileText(string? raw) => ProfileView(raw).Text;

    /// <summary>The profile text and the values it hid: they are also taken out of every other part of the bundle (a secret item name in a doctor line).</summary>
    public static (string Text, IReadOnlyList<string> Hidden) ProfileView(string? raw)
    {
        if (raw is null)
            return ("no profile file; defaults apply", []);
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(raw);
        }
        catch (JsonException e)
        {
            return ($"the profile is not valid JSON: {e.Message}", []);
        }
        var servers = node?["mcp_servers"] is JsonObject o ? o.Select(p => p.Key).ToList() : [];
        var hidden = new List<string>();
        node = Scrub(node, null, servers, hidden);
        return (node?.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? "null", hidden);
    }

    private static JsonNode? Scrub(JsonNode? node, string? key, List<string> servers, List<string> hidden)
    {
        switch (node)
        {
            case JsonObject obj:
                var copy = new JsonObject();
                foreach (var (name, value) in obj)
                    copy[ServerAlias(name, key, servers)] = Scrub(value, name, servers, hidden);
                return copy;
            case JsonArray array:
                return new JsonArray(array.Select(item => Scrub(item, key, servers, hidden)).ToArray());
            case JsonValue value when value.TryGetValue<string>(out var s):
                if (Hide(key))
                {
                    hidden.Add(s);
                    return JsonValue.Create("<hidden>");
                }
                return JsonValue.Create(servers.IndexOf(s) is var i and >= 0 ? $"server-{i + 1}" : s);
            default:
                return node?.DeepClone();
        }
    }

    private static string ServerAlias(string name, string? parent, List<string> servers) =>
        parent == "mcp_servers" && servers.IndexOf(name) is var i and >= 0 ? $"server-{i + 1}" : name;

    private static bool Hide(string? key) =>
        key is not null && (key is "name" or "namespace" or "owner" or "repository" or "repo" or "org"
            || key.Contains("secret", StringComparison.OrdinalIgnoreCase) || key.Contains("password", StringComparison.OrdinalIgnoreCase)
            || key.Contains("token", StringComparison.OrdinalIgnoreCase) || key.EndsWith("key", StringComparison.OrdinalIgnoreCase));

    /// <summary>The newest run in the log as a list of shapes: when, which node, which model, how many tokens, how it ended. Never the request, the prompts or the answer.</summary>
    public static string LastRun(string? log)
    {
        if (string.IsNullOrWhiteSpace(log))
            return "no run log yet";
        var records = new List<JsonNode>();
        foreach (var line in log.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                if (JsonNode.Parse(line) is JsonObject record)
                    records.Add(record);
            }
            catch (JsonException)
            {
                // A torn last line from a run that was still writing.
            }
        }
        var last = records.LastOrDefault(r => r["run_id"] is not null)?["run_id"]?.GetValue<string>();
        if (last is null)
            return "no run log yet";
        var shapes = records.Where(r => r["run_id"]?.GetValue<string>() == last).Select(Shape).ToArray();
        return new JsonArray(shapes).ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    private static JsonNode Shape(JsonNode record)
    {
        var shape = new JsonObject();
        foreach (var field in new[] { "type", "run_id", "node_id", "kind", "model", "started", "finished", "latency_ms", "tokens", "cache_rate", "intake_action", "executed_action", "preset", "credential" })
        {
            if (record[field] is { } value)
                shape[field] = value.DeepClone();
        }
        if (record["request"]?["context"]?["preset"] is { } requested)
            shape["preset"] = requested.DeepClone();
        if (record["result"] is JsonObject result)
        {
            shape["status"] = result["status"]?.DeepClone();
            shape["error"] = result["error"]?.DeepClone();
            shape["usage"] = result["usage"]?.DeepClone();
        }
        return shape;
    }
}
