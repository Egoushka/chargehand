using System.Text.Json;
using Chargehand.Modules.Pool.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Chargehand.Server;

/// <summary>
/// The queue's two writes on one item, next to <c>POST /v1/pool/items</c>: <c>DELETE /v1/pool/items/{key}</c> takes a queued item out of the line (it ends done with
/// reason <c>cancelled</c>; a claimed or otherwise finished one answers 409; the same call again answers 200), and <c>PUT /v1/pool/items/{key}/session</c> records the
/// session the caller ran the item on, which the item read then shows as <c>session</c>. <c>POST /v1/pool/items/{key}/done</c> closes an item enqueued with kind <c>session</c> (a named session ran it;
/// the pool never starts those): body <c>{"reason": "..."}</c> optional, answer 200 with <c>state</c> done and <c>finished</c> true, the same call again 200 too, a pool item 409. Owner only; a run token reaches nothing here.
/// </summary>
internal static class ConsolePoolItem
{
    public static void Map(WebApplication app)
    {
        app.MapDelete("/v1/pool/items/{key}", async (HttpContext ctx, string key) =>
        {
            if (ConsolePoolRead.Refuse(ctx) is { } refused)
                return refused;
            if (ctx.RequestServices.GetService<TaskPool>() is not { } pool)
                return Off();
            return (await pool.CancelAsync(key, SqlitePoolStore.CancelledReason, ctx.RequestAborted).ConfigureAwait(false)).Outcome switch
            {
                PoolCancel.Unknown => Answer("no such item", StatusCodes.Status404NotFound),
                PoolCancel.NotQueued => Answer("the item is no longer queued: a worker holds it or it finished", StatusCodes.Status409Conflict),
                var done => ChargehandServer.Json(new { key, state = "cancelled", reason = SqlitePoolStore.CancelledReason, cancelled = done == PoolCancel.Cancelled }, StatusCodes.Status200OK),
            };
        });
        app.MapPost("/v1/pool/items/{key}/done", async (HttpContext ctx, string key) =>
        {
            if (ConsolePoolRead.Refuse(ctx) is { } refused)
                return refused;
            if (ctx.RequestServices.GetService<TaskPool>() is not { } pool)
                return Off();
            string? reason = null;
            try
            {
                using var document = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted).ConfigureAwait(false);
                if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("reason", out var value) && value.ValueKind == JsonValueKind.String)
                    reason = value.GetString();
            }
            catch (JsonException)
            {
                // No body, or one that is not JSON: closing needs no argument.
            }
            return await pool.FinishSessionAsync(key, string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(), ctx.RequestAborted).ConfigureAwait(false) switch
            {
                PoolFinish.Unknown => Answer("no such item", StatusCodes.Status404NotFound),
                PoolFinish.NotSession => Answer("the item is a pool item: the pool ends it; only an item enqueued with kind session is closed here", StatusCodes.Status409Conflict),
                var closed => ChargehandServer.Json(new { key, state = "done", finished = true, closed = closed == PoolFinish.Done }, StatusCodes.Status200OK),
            };
        });
        app.MapPut("/v1/pool/items/{key}/session", async (HttpContext ctx, string key) =>
        {
            if (ConsolePoolRead.Refuse(ctx) is { } refused)
                return refused;
            if (ctx.RequestServices.GetService<TaskPool>() is not { } pool)
                return Off();
            string? session = null;
            try
            {
                using var document = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted).ConfigureAwait(false);
                if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("session", out var value) && value.ValueKind == JsonValueKind.String)
                    session = value.GetString();
            }
            catch (JsonException)
            {
            }
            if (string.IsNullOrWhiteSpace(session) || session.Length > 200 || session.Trim() != session)
                return Answer("the body is {\"session\": \"<id>\"}, 1 to 200 characters without surrounding spaces", StatusCodes.Status400BadRequest);
            return await pool.SetSessionAsync(key, session, ctx.RequestAborted).ConfigureAwait(false)
                ? ChargehandServer.Json(new { key, session }, StatusCodes.Status200OK)
                : Answer("no such item", StatusCodes.Status404NotFound);
        });
    }

    private static IResult Off() => Answer("the pool is off (http.pool)", StatusCodes.Status404NotFound);

    private static IResult Answer(string why, int status) => ChargehandServer.Json(ChargehandServer.Problem(why), status);
}
