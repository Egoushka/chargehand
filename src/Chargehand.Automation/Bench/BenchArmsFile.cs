using System.Text.Json;
using System.Text.Json.Serialization;

namespace Chargehand.Bench;

/// <summary>One arm of a benchmark: the configuration axes a run varies (ADR 0087, decision 6).</summary>
/// <param name="Runtime"><c>claude_code</c> (a driven session; the arm with id <c>bare</c> is the control arm of ADR 0080), <c>opencode</c> or <c>acp:&lt;agent&gt;</c>.</param>
/// <param name="Mcp">Names of entries of the profile's <c>mcp_servers</c>.</param>
/// <param name="ContainerRuntime">The sandbox's OCI runtime: <c>runc</c> or <c>runsc</c>.</param>
public sealed record BenchArmSpec(string Id, string Runtime, string? Model = null, string? Preset = null, IReadOnlyList<string>? Mcp = null, string? ContainerRuntime = null)
{
    public const string ClaudeCode = "claude_code", OpenCode = "opencode", AcpPrefix = "acp:";

    /// <summary>Why this arm cannot run yet, or null when the runner builds it. An arm that cannot be built is listed as not built, never faked.</summary>
    public string? NotBuilt =>
        Runtime == OpenCode ? "driven sessions are Claude Code (ADR 0039); OpenCode runs only through the code preset, which the benchmark runner does not drive yet"
        : Runtime.StartsWith(AcpPrefix, StringComparison.Ordinal) ? "ACP agents have no writing mode yet"
        : Model is not null ? "the runner does not pass a per-arm model yet"
        : Preset is not null ? "the runner does not pass a per-arm preset yet"
        : Mcp is { Count: > 0 } ? "the runner does not pass a per-arm MCP set yet"
        : ContainerRuntime is not (null or "runc") ? $"the sandbox runs on the container runtime of the profile; '{ContainerRuntime}' is not selectable per arm yet"
        : null;

    public bool IsBare => Id == BenchResults.BareArm;
}

/// <summary><c>bench-arms/v1</c>: the arms of one benchmark, each run over the same task set. The shorthand <c>--arm chargehand|bare</c> stays and means a file of one or two entries.</summary>
public sealed record BenchArmsFile(string Schema, IReadOnlyList<BenchArmSpec> Arms)
{
    public const string SchemaId = "bench-arms/v1";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    /// <summary>Reads and checks a file. <paramref name="mcpServers"/> are the names the profile defines; null skips that check.</summary>
    public static BenchArmsFile? Load(string json, IReadOnlySet<string>? mcpServers, out List<string> problems)
    {
        problems = [];
        BenchArmsFile? file;
        try
        {
            file = JsonSerializer.Deserialize<BenchArmsFile>(json, Options);
        }
        catch (JsonException e)
        {
            problems.Add($"not a {SchemaId} file: {e.Message}");
            return null;
        }
        if (file is null || file.Schema != SchemaId || file.Arms is null)
        {
            problems.Add($"not a {SchemaId} file: schema must be \"{SchemaId}\" and arms a list");
            return null;
        }
        if (file.Arms.Count == 0)
            problems.Add("arms is empty");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var arm in file.Arms)
        {
            if (string.IsNullOrWhiteSpace(arm.Id) || arm.Id.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')))
                problems.Add($"arm id '{arm.Id}' must be letters, digits, '-', '_' or '.'");
            else if (!seen.Add(arm.Id))
                problems.Add($"arm id '{arm.Id}' appears twice");
            if (arm.Runtime is not (BenchArmSpec.ClaudeCode or BenchArmSpec.OpenCode) && !(arm.Runtime?.StartsWith(BenchArmSpec.AcpPrefix, StringComparison.Ordinal) == true && arm.Runtime.Length > BenchArmSpec.AcpPrefix.Length))
                problems.Add($"arm '{arm.Id}': runtime '{arm.Runtime}' is not claude_code, opencode or acp:<agent>");
            if (arm.ContainerRuntime is not (null or "runc" or "runsc"))
                problems.Add($"arm '{arm.Id}': container_runtime '{arm.ContainerRuntime}' is not runc or runsc");
            if (arm.Id == BenchResults.BareArm && (arm.Runtime != BenchArmSpec.ClaudeCode || arm.Preset is not null || arm.Mcp is { Count: > 0 }))
                problems.Add("arm 'bare' is the control arm: claude_code, no preset, no MCP set");
            if (mcpServers is not null)
                foreach (var name in arm.Mcp ?? [])
                    if (!mcpServers.Contains(name))
                        problems.Add($"arm '{arm.Id}': mcp '{name}' is not an entry of the profile's mcp_servers");
        }
        return problems.Count == 0 ? file : null;
    }

    /// <summary>The file the shorthand <c>--arm</c> stands for.</summary>
    public static BenchArmsFile Shorthand(string arm) => new(SchemaId, [new BenchArmSpec(arm, BenchArmSpec.ClaudeCode)]);
}
