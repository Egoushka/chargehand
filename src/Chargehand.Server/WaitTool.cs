using System.Text.Json;
using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Pool.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Chargehand.Server;

/// <summary>
/// MCP tool "wait": a pool worker's item waits on a condition instead of keeping a model session open (ADR 0106). The waiter, which is code,
/// queues one continuation item when the condition ends. The owner, or a session holding its own worker's run token, may put items to wait.
/// </summary>
public static class WaitTool
{
    public const string Name = "wait";

    private const string Schema = """
        {"type":"object","properties":{
          "worker":{"type":"string","description":"The pool worker that holds the item."},
          "item":{"type":"string","description":"The item's key, as the pool returned it."},
          "kind":{"type":"string","enum":["pr","run","train","deploy","child","session","http","file"],"description":"pr: a pull request is merged, green or red. run: a CI run completes. train: the train merges a pull request. deploy: a commit is live on the box. child or session: a run finishes. http: a URL answers with a status. file: a path exists."},
          "key":{"type":"string","description":"The condition after kind:, such as owner/repo#7 merged (pr), 123 done (run), 1401 merged (train), abc1234 live or deploy/tag live (deploy), id done (child or session), https://host/path 200 (http), /abs/path by:PID (file)."},
          "done":{"type":"string","description":"What is finished."},
          "left":{"type":"string","description":"What the successor does once the wait ends."}},
         "required":["worker","item","kind","key","done","left"],"additionalProperties":false}
        """;

    public static McpServerTool Create()
    {
        var tool = McpServerTool.Create(CallAsync, new McpServerToolCreateOptions
        {
            Name = Name,
            Description = "Put a claimed pool item to wait on a pull request, CI run, train, deploy, run or session, URL status or file, and release the worker; no model runs while it waits. "
                        + "When the condition ends the pool queues one continuation item with a resume card. Refused when the condition cannot be watched or the worker does not hold the item.",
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
        if (Read(context.Params?.Arguments) is not { } wait)
            return Error("invalid: worker, item, kind, key, done and left are all strings");
        var http = context.Services!.GetService<IHttpContextAccessor>()?.HttpContext;
        var scope = http?.Items[RunScope.ItemKey] as RunTokenClaims;
        if (http is null || (scope is null && PrincipalHttp.Of(http) is not { IsOwner: true }))
            return Error("forbidden: only the owner puts pool items to wait");
        if (scope is not null && (scope.Worker is not { Length: > 0 } worker || !string.Equals(worker, wait.Worker, StringComparison.Ordinal)))
            return Error("forbidden: a run token may wait only for its own pool worker");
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
