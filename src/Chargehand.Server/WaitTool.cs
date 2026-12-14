using System.Text.Json;
using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Pool.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Chargehand.Server;

/// <summary>
/// MCP tool "wait": a pool worker's item waits on a pull request or a CI run instead of keeping a model session open (ADR 0106). The waiter, which is code,
/// queues one continuation item when the condition ends. Owner only, like <see cref="EnqueueTool"/>: it moves items of the owner's pool.
/// </summary>
public static class WaitTool
{
    public const string Name = "wait";

    private const string Schema = """
        {"type":"object","properties":{
          "worker":{"type":"string","description":"The pool worker that holds the item."},
          "item":{"type":"string","description":"The item's key, as the pool returned it."},
          "kind":{"type":"string","enum":["merge","run"],"description":"merge: a pull request is merged or closed. run: a CI run completes."},
          "key":{"type":"string","description":"owner/repo#number of the pull request or the run."},
          "done":{"type":"string","description":"What is finished."},
          "left":{"type":"string","description":"What the successor does once the wait ends."}},
         "required":["worker","item","kind","key","done","left"],"additionalProperties":false}
        """;

    public static McpServerTool Create()
    {
        var tool = McpServerTool.Create(CallAsync, new McpServerToolCreateOptions
        {
            Name = Name,
            Description = "Put a claimed pool item to wait on a pull request merge or a CI run and release the worker; no model runs while it waits. "
                        + "When the condition ends the pool queues one continuation item with a resume card. Refused when no probe watches the kind or the worker does not hold the item.",
            ReadOnly = false,
            Destructive = false,
            Idempotent = false,
        });
        tool.ProtocolTool.InputSchema = JsonDocument.Parse(Schema).RootElement.Clone();
        return tool;
    }

    private static async Task<CallToolResult> CallAsync(RequestContext<CallToolRequestParams> context, CancellationToken ct)
    {
        if (context.Services!.GetService<PoolWaiter>() is not { } waiter)
            return Error("the pool is off (http.pool)");
        var http = context.Services!.GetService<IHttpContextAccessor>()?.HttpContext;
        if (http is null || http.Items.ContainsKey(RunScope.ItemKey) || PrincipalHttp.Of(http) is not { IsOwner: true })
            return Error("forbidden: only the owner puts pool items to wait");
        if (Read(context.Params?.Arguments) is not { } wait)
            return Error("invalid: worker, item, kind, key, done and left are all strings");
        if (await waiter.DeclareAsync(wait.Worker, wait.Item, wait.Condition, wait.Card, ct).ConfigureAwait(false) is { } refusal)
            return Error($"{refusal.Code}: {refusal.Message}");
        return new CallToolResult { Content = [new TextContentBlock { Text = "waiting" }] };
    }

    internal sealed record Request(string Worker, string Item, WaitCondition Condition, ResumeCard Card);

    internal static Request? Read(IDictionary<string, JsonElement>? arguments)
    {
        string? Text(string name) => arguments?.TryGetValue(name, out var v) == true && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
        if (Text("worker") is not { } worker || Text("item") is not { } item || Text("kind") is not { } kind || Text("key") is not { } key
            || Text("done") is not { } done || Text("left") is not { } left)
            return null;
        return new Request(worker, item, new WaitCondition(kind, key), new ResumeCard(done, left, $"Waiting on {kind} {key}.", worker));
    }

    private static CallToolResult Error(string text) => new() { IsError = true, Content = [new TextContentBlock { Text = text }] };
}
