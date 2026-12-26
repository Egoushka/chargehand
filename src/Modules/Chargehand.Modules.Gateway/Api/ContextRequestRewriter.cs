using System.Text.Json;

namespace Chargehand.Modules.Gateway.Api;

/// <summary>Reads and rewrites model request bodies without reflection, preserving every field the gateway does not change.</summary>
internal static class ContextRequestRewriter
{
    public static string? ReadModel(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("model", out var model)
                && model.ValueKind == JsonValueKind.String ? model.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool HasField(byte[] body, string field)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(field, out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Adds the native <c>context_management</c>-shaped object named by <paramref name="dialect"/>. Returns null when the body is not a JSON object.</summary>
    public static byte[]? AddNativeEdit(byte[] body, NativeContextDialect dialect, ContextEditPlan plan)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var property in document.RootElement.EnumerateObject())
                    property.WriteTo(writer);
                writer.WritePropertyName(dialect.RequestField);
                writer.WriteStartObject();
                writer.WritePropertyName(dialect.EditsField);
                writer.WriteStartArray();
                WriteEdit(writer, dialect.Strategy, plan);
                writer.WriteEndArray();
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            return stream.ToArray();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void WriteEdit(Utf8JsonWriter writer, string strategy, ContextEditPlan plan)
    {
        writer.WriteStartObject();
        writer.WriteString("type", strategy);
        WriteTypedValue(writer, "trigger", "input_tokens", plan.TriggerTokens);
        WriteTypedValue(writer, "keep", "tool_uses", plan.KeepToolUses);
        WriteTypedValue(writer, "clear_at_least", "input_tokens", plan.ClearAtLeastTokens);
        writer.WriteBoolean("clear_tool_inputs", plan.ClearToolInputs);
        if (plan.ExcludeTools.Count > 0)
        {
            writer.WritePropertyName("exclude_tools");
            writer.WriteStartArray();
            foreach (var tool in plan.ExcludeTools)
                writer.WriteStringValue(tool);
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
    }

    private static void WriteTypedValue(Utf8JsonWriter writer, string name, string type, long value)
    {
        writer.WritePropertyName(name);
        writer.WriteStartObject();
        writer.WriteString("type", type);
        writer.WriteNumber("value", value);
        writer.WriteEndObject();
    }

    /// <summary>Replaces the content of all but the newest <paramref name="keep"/> clearable tool results with a placeholder carrying the tool_use id (CE-3).</summary>
    public static (byte[] Body, int Cleared) ClearOldToolResults(byte[] body, int keep, bool clearToolInputs, IReadOnlyList<string> excludeTools)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("messages", out var messages)
                || messages.ValueKind != JsonValueKind.Array)
                return (body, 0);
            var scan = ScanMessages(messages);
            var excluded = new HashSet<string>(excludeTools, StringComparer.Ordinal);
            var candidates = scan.Results.Where(r => r.Id is null || !scan.ToolNames.TryGetValue(r.Id, out var name) || !excluded.Contains(name)).ToList();
            var clearCount = Math.Max(0, candidates.Count - Math.Max(0, keep));
            if (clearCount == 0)
                return (body, 0);
            var toClear = candidates.Take(clearCount).ToList();
            var clearResults = toClear.Select(r => (r.Message, r.Block)).ToHashSet();
            var clearIds = toClear.Where(r => r.Id is not null).Select(r => r.Id!).ToHashSet(StringComparer.Ordinal);
            HashSet<(int Message, int Block)> clearUses = clearToolInputs
                ? scan.ToolUses.Where(u => clearIds.Contains(u.Key)).Select(u => u.Value).ToHashSet()
                : [];
            var placeholders = toClear.ToDictionary(r => (r.Message, r.Block), r => r.Id);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.NameEquals("messages"))
                    {
                        writer.WritePropertyName("messages");
                        WriteMessages(writer, property.Value, clearResults, clearUses, placeholders);
                    }
                    else
                    {
                        property.WriteTo(writer);
                    }
                }
                writer.WriteEndObject();
            }
            return (stream.ToArray(), clearCount);
        }
        catch (JsonException)
        {
            return (body, 0);
        }
    }

    private static (List<(int Message, int Block, string? Id)> Results, Dictionary<string, string> ToolNames, Dictionary<string, (int Message, int Block)> ToolUses)
        ScanMessages(JsonElement messages)
    {
        var results = new List<(int Message, int Block, string? Id)>();
        var toolNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var toolUses = new Dictionary<string, (int Message, int Block)>(StringComparer.Ordinal);
        var messageIndex = 0;
        foreach (var message in messages.EnumerateArray())
        {
            if (message.ValueKind == JsonValueKind.Object && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                var blockIndex = 0;
                foreach (var block in content.EnumerateArray())
                {
                    if (block.ValueKind == JsonValueKind.Object && TryString(block, "type") is { } type)
                    {
                        if (type == "tool_result")
                            results.Add((messageIndex, blockIndex, TryString(block, "tool_use_id")));
                        else if (type == "tool_use" && TryString(block, "id") is { } id)
                        {
                            toolUses[id] = (messageIndex, blockIndex);
                            if (TryString(block, "name") is { } name)
                                toolNames[id] = name;
                        }
                    }
                    blockIndex++;
                }
            }
            messageIndex++;
        }
        return (results, toolNames, toolUses);
    }

    private static string? TryString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static void WriteMessages(Utf8JsonWriter writer, JsonElement messages, HashSet<(int, int)> clearResults, HashSet<(int, int)> clearUses,
        Dictionary<(int, int), string?> placeholders)
    {
        writer.WriteStartArray();
        var messageIndex = 0;
        foreach (var message in messages.EnumerateArray())
        {
            if (message.ValueKind != JsonValueKind.Object)
            {
                message.WriteTo(writer);
                messageIndex++;
                continue;
            }
            writer.WriteStartObject();
            foreach (var property in message.EnumerateObject())
            {
                if (property.NameEquals("content") && property.Value.ValueKind == JsonValueKind.Array)
                {
                    writer.WritePropertyName("content");
                    writer.WriteStartArray();
                    var blockIndex = 0;
                    foreach (var block in property.Value.EnumerateArray())
                    {
                        if (block.ValueKind == JsonValueKind.Object && clearResults.Contains((messageIndex, blockIndex)))
                            WriteClearedToolResult(writer, block, placeholders[(messageIndex, blockIndex)]);
                        else if (block.ValueKind == JsonValueKind.Object && clearUses.Contains((messageIndex, blockIndex)))
                            WriteClearedToolUse(writer, block);
                        else
                            block.WriteTo(writer);
                        blockIndex++;
                    }
                    writer.WriteEndArray();
                }
                else
                {
                    property.WriteTo(writer);
                }
            }
            writer.WriteEndObject();
            messageIndex++;
        }
        writer.WriteEndArray();
    }

    private static void WriteClearedToolResult(Utf8JsonWriter writer, JsonElement block, string? id)
    {
        writer.WriteStartObject();
        var wroteContent = false;
        foreach (var property in block.EnumerateObject())
        {
            if (property.NameEquals("content"))
            {
                writer.WriteString("content", $"[cleared tool result: {id ?? "unknown"}]");
                wroteContent = true;
            }
            else
            {
                property.WriteTo(writer);
            }
        }
        if (!wroteContent)
            writer.WriteString("content", $"[cleared tool result: {id ?? "unknown"}]");
        writer.WriteEndObject();
    }

    private static void WriteClearedToolUse(Utf8JsonWriter writer, JsonElement block)
    {
        writer.WriteStartObject();
        var wroteInput = false;
        foreach (var property in block.EnumerateObject())
        {
            if (property.NameEquals("input"))
            {
                writer.WritePropertyName("input");
                writer.WriteStartObject();
                writer.WriteEndObject();
                wroteInput = true;
            }
            else
            {
                property.WriteTo(writer);
            }
        }
        if (!wroteInput)
        {
            writer.WritePropertyName("input");
            writer.WriteStartObject();
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
    }
}
