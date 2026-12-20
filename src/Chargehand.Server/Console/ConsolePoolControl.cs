using System.Globalization;
using System.Text.Json;
using Chargehand.Modules.Pool.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Chargehand.Server;

/// <summary>
/// The owner's control of the pool (docs/specs/2026-12-20-pool-control-api.md). <c>GET /v1/pool/control</c> reads the pause, the ration, the workers it allows and why, the held
/// areas and the newest 50 changes; <c>PUT /v1/pool/control</c> sets <c>paused</c> and/or <c>ration_percent</c> (0 to 100, <c>null</c> = auto). An area is named in the body, not the
/// path, because areas contain slashes: <c>POST /v1/pool/scopes/hold|release|run-now</c> take <c>{"repository", "area"}</c> and <c>POST /v1/pool/scopes/priority</c> adds
/// <c>"priority"</c> (0 to 100); <c>PUT /v1/pool/items/{key}/priority</c> takes <c>{"priority"}</c>. Unknown scope or item 404; a bad body 400. Owner only; a run token reaches nothing here.
/// </summary>
internal static class ConsolePoolControl
{
    // derive: one screen of recent changes for the Pool page; the full history stays in the control_log table
    private const int LogLimit = 50;

    public static void Map(WebApplication app)
    {
        app.MapGet("/v1/pool/control", async (HttpContext ctx) =>
        {
            if (Gate(ctx, out var pool) is { } refused)
                return refused;
            return ChargehandServer.Json(await ViewAsync(pool, ctx.RequestAborted).ConfigureAwait(false), StatusCodes.Status200OK);
        });
        app.MapPut("/v1/pool/control", async (HttpContext ctx) =>
        {
            if (Gate(ctx, out var pool) is { } refused)
                return refused;
            var body = await ReadAsync(ctx).ConfigureAwait(false);
            if (body is null)
                return Answer("the body is a JSON object with paused (bool) and/or ration_percent (0 to 100, or null for auto)", StatusCodes.Status400BadRequest);
            bool? paused = null;
            if (body.Value.TryGetProperty("paused", out var p))
            {
                if (p.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return Answer("paused is true or false", StatusCodes.Status400BadRequest);
                paused = p.GetBoolean();
            }
            var setRation = body.Value.TryGetProperty("ration_percent", out var r);
            int? ration = null;
            if (setRation && r.ValueKind != JsonValueKind.Null)
            {
                if (r.ValueKind != JsonValueKind.Number || !r.TryGetInt32(out var value) || value is < 0 or > 100)
                    return Answer("ration_percent is a whole number from 0 to 100, or null for auto", StatusCodes.Status400BadRequest);
                ration = value;
            }
            if (paused is null && !setRation)
                return Answer("send paused and/or ration_percent", StatusCodes.Status400BadRequest);
            await pool.SetControlAsync(paused, setRation, ration, "owner", ctx.RequestAborted).ConfigureAwait(false);
            return ChargehandServer.Json(await ViewAsync(pool, ctx.RequestAborted).ConfigureAwait(false), StatusCodes.Status200OK);
        });
        app.MapPost("/v1/pool/scopes/hold", async (HttpContext ctx) =>
        {
            return await Scope(ctx, false, async (pool, scope, _) =>
                await pool.HoldScopeAsync(scope, "owner", ctx.RequestAborted).ConfigureAwait(false) ? Done(scope, "held") : NoScope()).ConfigureAwait(false);
        });
        app.MapPost("/v1/pool/scopes/release", async (HttpContext ctx) =>
        {
            return await Scope(ctx, false, async (pool, scope, _) =>
                await pool.ReleaseScopeAsync(scope, "owner", ctx.RequestAborted).ConfigureAwait(false) ? Done(scope, "released") : NoScope()).ConfigureAwait(false);
        });
        app.MapPost("/v1/pool/scopes/priority", async (HttpContext ctx) =>
        {
            return await Scope(ctx, true, async (pool, scope, priority) =>
                await pool.SetScopePriorityAsync(scope, priority, "owner", ctx.RequestAborted).ConfigureAwait(false) > 0
                    ? Done(scope, "priority " + priority.ToString(CultureInfo.InvariantCulture)) : NoScope()).ConfigureAwait(false);
        });
        app.MapPost("/v1/pool/scopes/run-now", async (HttpContext ctx) =>
        {
            return await Scope(ctx, false, async (pool, scope, _) =>
            {
                var result = await pool.RunNowAsync(scope, "owner", ctx.RequestAborted).ConfigureAwait(false);
                return result.Outcome switch
                {
                    PoolRunNow.NoQueuedItems => NoScope(),
                    PoolRunNow.WorkerLive => Answer(result.Detail!, StatusCodes.Status409Conflict),
                    PoolRunNow.Refused => ChargehandServer.Json(new { repository = scope.Repository, area = scope.Area, started = false, refused = result.Detail }, StatusCodes.Status200OK),
                    _ => ChargehandServer.Json(new { repository = scope.Repository, area = scope.Area, started = true, worker = result.Worker }, StatusCodes.Status200OK),
                };
            }).ConfigureAwait(false);
        });
        app.MapPut("/v1/pool/items/{key}/priority", async (HttpContext ctx, string key) =>
        {
            if (Gate(ctx, out var pool) is { } refused)
                return refused;
            var body = await ReadAsync(ctx).ConfigureAwait(false);
            if (Priority(body) is not { } priority)
                return Answer("the body is {\"priority\": 0 to 100}", StatusCodes.Status400BadRequest);
            return await pool.SetItemPriorityAsync(key, priority, "owner", ctx.RequestAborted).ConfigureAwait(false)
                ? ChargehandServer.Json(new { key, priority }, StatusCodes.Status200OK)
                : Answer("no such queued item", StatusCodes.Status404NotFound);
        });
    }

    private static async Task<IResult> Scope(HttpContext ctx, bool needsPriority, Func<TaskPool, PoolScope, int, Task<IResult>> act)
    {
        if (Gate(ctx, out var pool) is { } refused)
            return refused;
        var body = await ReadAsync(ctx).ConfigureAwait(false);
        string? repository = null, area = null;
        if (body is { } root)
        {
            repository = root.TryGetProperty("repository", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            area = root.TryGetProperty("area", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
        }
        var priority = 0;
        if (needsPriority)
        {
            if (Priority(body) is not { } value)
                return Answer("priority is a whole number from 0 to 100", StatusCodes.Status400BadRequest);
            priority = value;
        }
        if (string.IsNullOrWhiteSpace(repository) || string.IsNullOrWhiteSpace(area))
            return Answer("the body is {\"repository\": \"owner/name\", \"area\": \"...\"}", StatusCodes.Status400BadRequest);
        return await act(pool, new PoolScope(repository, area), priority).ConfigureAwait(false);
    }

    private static async Task<object> ViewAsync(TaskPool pool, CancellationToken ct)
    {
        var control = await pool.ControlAsync(ct).ConfigureAwait(false);
        var cores = HostLoad.Cores();
        var live = (await pool.AllLiveWorkersAsync(ct).ConfigureAwait(false)).Count;
        int? allowed = control.RationPercent is { } percent ? RationCheck.Allowed(cores, percent) : null;
        var why = control.Paused ? "paused by the owner: no worker starts"
            : allowed is { } n ? string.Create(CultureInfo.InvariantCulture, $"the ration of {control.RationPercent}% of {cores} cores allows {n} worker(s); {live} running")
            : string.Create(CultureInfo.InvariantCulture, $"auto: the capacity check derives the room from the live host ({cores} cores); {live} worker(s) running");
        var held = await pool.HeldScopesAsync(ct).ConfigureAwait(false);
        var log = await pool.ControlLogAsync(LogLimit, ct).ConfigureAwait(false);
        return new
        {
            paused = control.Paused,
            ration_percent = control.RationPercent,
            auto = control.RationPercent is null,
            cores,
            allowed_workers = allowed,
            live_workers = live,
            why,
            held = held.Select(s => new { repository = s.Repository, area = s.Area }),
            log = log.Select(c => new { at = c.At, who = c.Who, field = c.Field, old = c.Old, @new = c.New }),
        };
    }

    private static int? Priority(JsonElement? body) =>
        body is { } root && root.TryGetProperty("priority", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var value) && value is >= 0 and <= 100 ? value : null;

    private static async Task<JsonElement?> ReadAsync(HttpContext ctx)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted).ConfigureAwait(false);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IResult? Gate(HttpContext ctx, out TaskPool pool)
    {
        pool = null!;
        if (ConsolePoolRead.Refuse(ctx) is { } refused)
            return refused;
        if (ctx.RequestServices.GetService<TaskPool>() is not { } found)
            return Answer("the pool is off (http.pool)", StatusCodes.Status404NotFound);
        pool = found;
        return null;
    }

    private static IResult Done(PoolScope scope, string state) => ChargehandServer.Json(new { repository = scope.Repository, area = scope.Area, state }, StatusCodes.Status200OK);

    private static IResult NoScope() => Answer("no queued item in that repository and area", StatusCodes.Status404NotFound);

    private static IResult Answer(string why, int status) => ChargehandServer.Json(ChargehandServer.Problem(why), status);
}
