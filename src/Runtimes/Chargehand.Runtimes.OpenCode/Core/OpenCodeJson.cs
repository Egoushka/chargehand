using System.Text.Json;
using System.Text.Json.Serialization;
using Chargehand.Runtimes.OpenCode.Api;

namespace Chargehand.Runtimes.OpenCode.Core;

internal sealed record PromptBody(string Text);

internal sealed record ForkBody(string? Before);

internal sealed record CompactBody(string Delivery);

internal sealed record ReplyBody(string Decision, string? Message);

internal sealed record ValueBody(string Value);

internal sealed record ConfigBody(McpConfigBody Config);

internal sealed record DirectoryBody(string Directory);

internal sealed record GenerateBody(string Prompt, ModelBody? Model);

/// <summary>The OpenCode wire bodies without reflection (ADR 0060): the server's default camelCase names, nulls left out.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CreateSessionBody))]
[JsonSerializable(typeof(SessionInfo))]
[JsonSerializable(typeof(ModelBody))]
[JsonSerializable(typeof(LocationBody))]
[JsonSerializable(typeof(RuleBody))]
[JsonSerializable(typeof(McpConfigBody))]
[JsonSerializable(typeof(PromptBody))]
[JsonSerializable(typeof(ForkBody))]
[JsonSerializable(typeof(CompactBody))]
[JsonSerializable(typeof(ReplyBody))]
[JsonSerializable(typeof(ValueBody))]
[JsonSerializable(typeof(ConfigBody))]
[JsonSerializable(typeof(DirectoryBody))]
[JsonSerializable(typeof(GenerateBody))]
internal sealed partial class OpenCodeJsonContext : JsonSerializerContext;
