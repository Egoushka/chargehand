using System.Text.Json;
using System.Text.Json.Serialization;

namespace Chargehand.Runtimes.ClaudeCode.Core;

/// <summary>The <c>--mcp-config</c> file without reflection (ADR 0060): the CLI's camelCase names, nulls left out.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(McpConfig))]
internal sealed partial class ClaudeCodeJsonContext : JsonSerializerContext;

internal sealed record McpConfig(Dictionary<string, McpServer> McpServers);

internal sealed record McpServer(string? Type = null, string? Url = null, Dictionary<string, string>? Headers = null, string? Command = null, List<string>? Args = null, Dictionary<string, string>? Env = null);
