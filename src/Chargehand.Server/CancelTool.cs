using System.Text.Json;
using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Pool.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Chargehand.Server;

/// <summary>
/// MCP tool "cancel": takes queued pool items out of the queue with a reason. A queued item becomes cancelled and never starts; an item a worker holds or waits on is refused, and the
/// refusal names the worker. Owner only, like <see cref="EnqueueTool"/>: it changes the owner's pool.
/// </summary>
public static class CancelTool
{
    public const string Name = "cancel";

    private const string Schema = """
        {"type":"object","properties":{
          "keys":{"type":"array","items":{"type":"string"},"minItems":1,"description":"The keys of the queued items, as the pool returned them."},
          "reason":{"type":"string","description":"Why they leave the queue; recorded on each item."}},
         "required":["keys","reason"],"additionalProperties":false}
        """;

    public static McpServerTool Create()
    {
        var tool = McpServerTool.Create(CallAsync, new McpServerToolCreateOptions
        {
            Name = Name,
            Description = "Cancel queued pool items: each leaves the queue with your reason and time and never starts. An item a worker holds or waits on is refused, naming the worker. "
                        + "Cancelling a cancelled item is a no-op. The pool also cancels items by itself when their issue closes or a pull request already closes it.",
            ReadOnly = false,
            Destructive = true,
            Idempotent = true,
        });
        tool.ProtocolTool.InputSchema = JsonDocument.Parse(Schema).RootElement.Clone();
        return tool;
    }

    private static async Task<CallToolResult> CallAsync(RequestContext<CallToolRequestParams> context, CancellationToken ct)
    {
        if (context.Services!.GetService<TaskPool>() is not { } pool)
            return Error("the pool is off (http.pool)");
        var http = context.Services!.GetService<IHttpContextAccessor>()?.HttpContext;
        if (http is null || http.Items.ContainsKey(RunScope.ItemKey) || PrincipalHttp.Of(http) is not { IsOwner: true })
            return Error("forbidden: only the owner cancels pool items");
        if (Read(context.Params?.Arguments) is not { } request)
            return Error("invalid: keys is a list of strings and reason is a string");
        var lines = new List<string>();
        var refused = false;
        foreach (var key in request.Keys)
        {
            var result = await pool.CancelAsync(key, request.Reason, ct).ConfigureAwait(false);
            refused |= result.Outcome is PoolCancel.NotQueued or PoolCancel.Unknown;
            lines.Add(Line(key, result));
        }
        return new CallToolResult { IsError = refused ? true : null, Content = [new TextContentBlock { Text = string.Join('\n', lines) }] };
    }

    internal static string Line(string key, PoolCancelResult result) => result.Outcome switch
    {
        PoolCancel.Cancelled => $"{key}: cancelled",
        PoolCancel.AlreadyCancelled => $"{key}: already cancelled",
        PoolCancel.NotQueued => $"{key}: refused, worker {result.Worker ?? "unknown"} holds it; stop the worker first",
        _ => $"{key}: unknown item",
    };

    internal sealed record Request(IReadOnlyList<string> Keys, string Reason);

    internal static Request? Read(IDictionary<string, JsonElement>? arguments)
    {
        if (arguments is null || !arguments.TryGetValue("keys", out var keys) || keys.ValueKind != JsonValueKind.Array
            || !arguments.TryGetValue("reason", out var reason) || reason.ValueKind != JsonValueKind.String || reason.GetString() is not { Length: > 0 } why)
            return null;
        var list = new List<string>();
        foreach (var key in keys.EnumerateArray())
        {
            if (key.ValueKind != JsonValueKind.String || key.GetString() is not { Length: > 0 } text)
                return null;
            list.Add(text);
        }
        return list.Count == 0 ? null : new Request(list, why);
    }

    private static CallToolResult Error(string text) => new() { IsError = true, Content = [new TextContentBlock { Text = text }] };
}
