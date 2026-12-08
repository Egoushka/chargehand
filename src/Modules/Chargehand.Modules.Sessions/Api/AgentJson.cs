using System.Text.Json;

namespace Chargehand.Modules.Sessions.Api;

/// <summary>Number reads the agents' stream folds share.</summary>
internal static class AgentJson
{
    internal static int? Int(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    internal static long Long(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
}
