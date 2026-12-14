using System.Text.Json;
using Chargehand.Modules.Economics.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace Chargehand.Server;

/// <summary>
/// The engine rung for one task, decided here (Rebuild 4.3, "move decisions, not code"): <c>POST /v1/route/rung</c> takes the task's words, tags, work kind, place and pin and answers the engine
/// (<c>free</c>, <c>haiku</c>, <c>sonnet</c>, <c>opus</c>), the class, why and who decided. The data it reads (classes, work kinds, tag rules, intake rules, step-ups) is held in the state directory:
/// <c>GET</c> and <c>PUT /v1/route/rungs</c>, and <c>POST /v1/route/rungs/up</c> with <c>{"key": "kind:NAME"|"class:NAME", "steps": N}</c> for what an outcome taught (0 clears it). Owner only.
/// </summary>
internal static class ConsoleRung
{
    public static void Map(WebApplication app, Func<HttpContext, ConsoleContext> context)
    {
        app.MapPost("/v1/route/rung", async (HttpContext ctx) =>
        {
            return ChargehandServer.OwnerOnly(ctx) ?? await DecideAsync(context(ctx), ctx);
        });
        app.MapGet("/v1/route/rungs", (HttpContext ctx) =>
        {
            return ChargehandServer.OwnerOnly(ctx) ?? With(context(ctx), s => Json(JsonSerializer.Serialize(s.Read(), RungJsonContext.Default.RungData), 200));
        });
        app.MapPut("/v1/route/rungs", async (HttpContext ctx) =>
        {
            return ChargehandServer.OwnerOnly(ctx) ?? await PutAsync(context(ctx), ctx);
        });
        app.MapPost("/v1/route/rungs/up", async (HttpContext ctx) =>
        {
            return ChargehandServer.OwnerOnly(ctx) ?? await UpAsync(context(ctx), ctx);
        });
    }

    private static IResult Json(string body, int status) => HttpResults.Text(body, "application/json", System.Text.Encoding.UTF8, status);

    private static IResult Bad(string why) => ChargehandServer.Json(ChargehandServer.Problem(why), StatusCodes.Status400BadRequest);

    private static IResult With(ConsoleContext c, Func<RungStore, IResult> act) =>
        c.Settings.StateDirectory is { Length: > 0 } dir
            ? act(new RungStore(Path.Combine(dir, "route-rungs.json")))
            : ChargehandServer.Json(ChargehandServer.Problem("this server has no state directory, so it keeps no rung data"), StatusCodes.Status409Conflict);

    private static async Task<T?> ReadAsync<T>(HttpContext ctx, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        try
        {
            return await JsonSerializer.DeserializeAsync(ctx.Request.Body, type, ctx.RequestAborted);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<IResult> DecideAsync(ConsoleContext c, HttpContext ctx)
    {
        if (await ReadAsync(ctx, RungJsonContext.Default.RungAsk) is not { } b)
            return Bad("the body must be a JSON object: {title, text, tags, kind, cwd, paths, pin, pin_class, classified}");
        var ask = b with { Pin = string.IsNullOrEmpty(b.Pin) ? null : b.Pin };
        return With(c, s =>
        {
            var data = s.Read();
            if (ask.Pin is not null && !RungRouter.IsEngine(data, ask.Pin))
                return Bad($"pin must be one of {string.Join(", ", RungRouter.Ladder.Concat(data.Engines))}");
            return RungRouter.Decide(data, ask) is { } d
                ? Json(JsonSerializer.Serialize(d, RungJsonContext.Default.RungDecision), 200)
                : ChargehandServer.Json(ChargehandServer.Problem("no rung data is set (PUT /v1/route/rungs first)"), StatusCodes.Status409Conflict);
        });
    }

    private static async Task<IResult> PutAsync(ConsoleContext c, HttpContext ctx)
    {
        if (await ReadAsync(ctx, RungJsonContext.Default.RungData) is not { } data)
            return Bad("the body must be the rung data as a JSON object");
        return With(c, s =>
        {
            return Json(JsonSerializer.Serialize(s.Replace(data), RungJsonContext.Default.RungData), 200);
        });
    }

    private static async Task<IResult> UpAsync(ConsoleContext c, HttpContext ctx)
    {
        if (await ReadAsync(ctx, RungJsonContext.Default.RungUp) is not { Steps: { } steps } b)
            return Bad("the body must be {key: \"kind:NAME\"|\"class:NAME\", steps: N}, or {kind|class, steps}");
        var key = b.Key is { Length: > 0 } k ? k : b.Kind is { Length: > 0 } kind ? $"kind:{kind}" : b.Class is { Length: > 0 } cls ? $"class:{cls}" : null;
        if (key is null || steps < 0)
            return Bad("name the key (kind:NAME or class:NAME) and a steps of 0 or more");
        return With(c, s => Json(JsonSerializer.Serialize(new RungUpAnswer(key, steps, s.SetUp(key, steps).Up), RungJsonContext.Default.RungUpAnswer), 200));
    }
}
