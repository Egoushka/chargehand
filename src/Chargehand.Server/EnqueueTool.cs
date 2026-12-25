using System.Text.Json;
using System.Text.Json.Serialization;
using Chargehand.Contracts;
using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Pool.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Chargehand.Server;

/// <summary>
/// MCP tool "enqueue": puts one task into the pool (ADR 0099). It never starts work; the pool's governor batches the queued items of an area into one
/// worker when its checks allow. Owner only: pool workers are charged to the automation account, so an account principal could otherwise spend it.
/// </summary>
public static class EnqueueTool
{
    public const string Name = "enqueue";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static McpServerTool Create()
    {
        var tool = McpServerTool.Create(CallAsync, new McpServerToolCreateOptions
        {
            Name = Name,
            Description = "Queue one task for chargehand's pool instead of doing it now. Items of the same repository and area run together in one worker, oldest first; "
                        + "items tied to a pull request and higher priority start first. Returns the item's key and its position in the queue.",
            ReadOnly = false,
            Destructive = false,
            Idempotent = false,
        });
        // The published schema is the tool's input schema, so the two cannot drift.
        tool.ProtocolTool.InputSchema = JsonDocument.Parse(ContractSchemas.Text(ContractSchemas.Enqueue)).RootElement.Clone();
        return tool;
    }

    private static async Task<CallToolResult> CallAsync(RequestContext<CallToolRequestParams> context, CancellationToken ct)
    {
        var http = context.Services!.GetService<IHttpContextAccessor>()?.HttpContext;
        // A session's run token resolves to the owner too; a run must not queue work for workers outside its own grant.
        if (http is null || http.Items.ContainsKey(RunScope.ItemKey) || PrincipalHttp.Of(http) is not { IsOwner: true })
            return Error("forbidden: only the owner enqueues into the pool");
        var outcome = await EnqueueAsync(context.Services!, context.Params?.Arguments, ct).ConfigureAwait(false);
        return outcome.Reply is { } reply
            ? new CallToolResult { Content = [new TextContentBlock { Text = JsonSerializer.Serialize(reply, Json) }] }
            : Error(outcome.Problem!);
    }

    /// <summary>The queue's one write, shared by the MCP tool and <c>POST /v1/pool/items</c>; the caller has already checked that the principal is the owner and not a run.</summary>
    internal static async Task<EnqueueOutcome> EnqueueAsync(IServiceProvider services, IDictionary<string, JsonElement>? arguments, CancellationToken ct)
    {
        if (services.GetService<TaskPool>() is not { } pool)
            return new(null, "the pool is off (http.pool)", EnqueueFailure.Off);
        var request = Read(arguments);
        if (request is null)
            return new(null, "invalid: priority and pull_request are integers; the other arguments are strings", EnqueueFailure.Invalid);
        // An item the caller's own session runs is never started here, so its repository is a label and need not be one a worker can start on.
        if (request.Kind is null && request.Repository is { } repository && services.GetService<PoolRunStarter>() is { } starter && !starter.Knows(repository))
            return new(null, "invalid: repository is not one of automation.github.repositories", EnqueueFailure.Invalid);
        var result = await pool.EnqueueAsync(request, ct).ConfigureAwait(false);
        if (result.Refusal is { } refusal)
            return new(null, $"{refusal.Code}: {refusal.Message}", refusal.Status == 400 ? EnqueueFailure.Invalid : EnqueueFailure.Refused);
        var item = result.Item!;
        // The same call serves an answer that is already there: today that is a task put again after its job ended.
        var answer = item is { Replayed: true, Job: { } job } && await pool.AnswerAsync(job, ct).ConfigureAwait(false) is { Ended: true } ended ? ended : null;
        return new(new Reply(item.Item.Key, item.Item.Repository, item.Item.Area, item.Position, item.Replayed, item.Item.Kind, item.Job, request.ReplyTo)
        {
            Answer = answer is null ? null : JsonSerializer.SerializeToElement(ConsolePoolAnswers.Row(answer), Json),
        }, null, EnqueueFailure.None);
    }

    internal static EnqueueRequest? Read(IDictionary<string, JsonElement>? arguments)
    {
        string? Text(string name) => arguments?.TryGetValue(name, out var v) == true && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        bool Wrong(string name, JsonValueKind kind) => arguments?.TryGetValue(name, out var v) == true && v.ValueKind is not JsonValueKind.Null && v.ValueKind != kind;
        if (Wrong("repository", JsonValueKind.String) || Wrong("area", JsonValueKind.String) || Wrong("title", JsonValueKind.String) || Wrong("body", JsonValueKind.String)
            || Wrong("idempotency_key", JsonValueKind.String) || Wrong("kind", JsonValueKind.String) || Wrong("ask", JsonValueKind.String) || Wrong("reply_to", JsonValueKind.String) || Wrong("acceptance", JsonValueKind.String) || Wrong("priority", JsonValueKind.Number) || Wrong("pull_request", JsonValueKind.Number))
            return null;
        int? Number(string name)
        {
            if (arguments?.TryGetValue(name, out var v) != true || v.ValueKind != JsonValueKind.Number)
                return null;
            return v.TryGetInt32(out var n) ? n : -1;
        }
        return new EnqueueRequest(Text("repository"), Text("area"), Text("title"), Text("body"), Number("priority") ?? 0, Number("pull_request"), Source: Name, IdempotencyKey: Text("idempotency_key"), Kind: Text("kind"))
        {
            Ask = Text("ask"),
            Acceptance = Text("acceptance"),
            ReplyTo = Text("reply_to"),
        };
    }

    private static CallToolResult Error(string text) => new() { IsError = true, Content = [new TextContentBlock { Text = text }] };

    internal enum EnqueueFailure { None, Off, Invalid, Refused }

    internal sealed record EnqueueOutcome(Reply? Reply, string? Problem, EnqueueFailure Failure);

    internal sealed record Reply(string Key, string Repository, string Area, int Position, bool Replayed = false, string? Kind = null, string? Job = null, string? ReplyTo = null)
    {
        public JsonElement? Answer { get; init; }
    }
}
