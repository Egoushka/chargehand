using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Chargehand.Server;

/// <summary>
/// <c>POST /v1/pool/items</c>: the queue's HTTP door (ADR 0099), the same write as the MCP tool "enqueue" so a launcher that has no MCP client queues a task
/// the same way. Owner only, and a run token reaches nothing here. The body is the tool's arguments; the answer is the item's key and its place in the line (201). With an
/// <c>idempotency_key</c> the same key again from the same source writes nothing and answers the first item (200, <c>replayed</c> true).
/// </summary>
internal static class ConsolePool
{
    public static void Map(WebApplication app) =>
        app.MapPost("/v1/pool/items", async (HttpContext ctx) =>
        {
            if (ChargehandServer.OwnerOnly(ctx) is { } refused)
                return refused;
            if (ctx.Items.ContainsKey(Chargehand.Modules.Accounts.Api.RunScope.ItemKey))
                return ChargehandServer.Json(ChargehandServer.Problem("forbidden: only the owner enqueues into the pool"), StatusCodes.Status403Forbidden);
            Dictionary<string, JsonElement> arguments;
            try
            {
                using var document = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted).ConfigureAwait(false);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    return Bad("the body is one JSON object");
                arguments = document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
            }
            catch (JsonException)
            {
                return Bad("the body is one JSON object");
            }
            var outcome = await EnqueueTool.EnqueueAsync(ctx.RequestServices, arguments, ctx.RequestAborted).ConfigureAwait(false);
            if (outcome.Reply is { } reply)
                return ChargehandServer.Json(reply, reply.Replayed ? StatusCodes.Status200OK : StatusCodes.Status201Created);
            var status = outcome.Failure switch
            {
                EnqueueTool.EnqueueFailure.Off => StatusCodes.Status404NotFound,
                EnqueueTool.EnqueueFailure.Invalid => StatusCodes.Status400BadRequest,
                _ => StatusCodes.Status409Conflict,
            };
            return ChargehandServer.Json(ChargehandServer.Problem(outcome.Problem!), status);
        });

    private static IResult Bad(string why) => ChargehandServer.Json(ChargehandServer.Problem(why), StatusCodes.Status400BadRequest);
}
