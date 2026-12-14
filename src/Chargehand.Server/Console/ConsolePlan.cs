using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Chargehand.Server;

/// <summary>The plan-window hold door: <c>POST /v1/admit/plan</c> says whether a start may spend plan window. The body carries what only the caller can read: <c>windows</c> (<c>id</c> five_hour or seven_day,
/// <c>used</c> a fraction 0 to 1, <c>resets_at</c> epoch ms), <c>sessions</c> (<c>id</c>, <c>working</c>, <c>has_wait</c>, <c>typing</c>, <c>updated_at</c> epoch ms), <c>pause_percent</c> (the owner's five-hour knob, null = none),
/// <c>lifted</c> (the owner lifted the derived holds), <c>opus_share</c> (<c>five_hour</c>, <c>seven_day</c>: Opus as a fraction of recent spend) and <c>cache_ttl_ms</c>. With windows the call is a reading (kept for the pace,
/// the spread and the per-session use); without it only the sessions and knobs refresh. <c>GET /v1/admit/plan</c> answers from the last state. The answer carries <c>start</c> and <c>urgent_start</c>
/// (<c>wait</c>, <c>why</c>), the <c>level</c> (ok, watch, tight, hold), the <c>reasons</c> and <c>age_seconds</c> (how old the last reading is; it survives a restart). Owner only. No reading yet means no hold.</summary>
internal static class ConsolePlan
{
    public static void Map(WebApplication app, Func<HttpContext, ConsoleContext> context)
    {
        // Block bodies: an expression body would convert to RequestDelegate and answer 200 with no body (see ConsoleRoutes).
        app.MapPost("/v1/admit/plan", async (HttpContext ctx) =>
        {
            return ChargehandServer.OwnerOnly(ctx) ?? await TakeAsync(context(ctx), ctx);
        });
        app.MapGet("/v1/admit/plan", (HttpContext ctx) =>
        {
            return ChargehandServer.OwnerOnly(ctx) ?? ChargehandServer.Json(Shown(context(ctx).Runs.Plan.Current()), StatusCodes.Status200OK);
        });
    }

    private static async Task<IResult> TakeAsync(ConsoleContext c, HttpContext ctx)
    {
        var problems = new List<string>();
        PlanReading? input;
        try
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
            input = doc.RootElement.ValueKind == JsonValueKind.Object ? Parse(doc.RootElement, problems) : null;
            if (input is null && problems.Count == 0)
                problems.Add("the body must be a JSON object");
        }
        catch (JsonException)
        {
            return ChargehandServer.Json(ChargehandServer.Problem("the body is not valid JSON"), StatusCodes.Status400BadRequest);
        }
        return problems.Count > 0 || input is null
            ? ChargehandServer.Json(ChargehandServer.Problem(string.Join("; ", problems)), StatusCodes.Status400BadRequest)
            : ChargehandServer.Json(Shown(c.Runs.Plan.Take(input)), StatusCodes.Status200OK);
    }

    private static PlanReading? Parse(JsonElement root, List<string> problems)
    {
        var windows = Windows(root, problems);
        var sessions = root.TryGetProperty("sessions", out var s) && s.ValueKind == JsonValueKind.Array ? Sessions(s, problems) : null;
        var pauseGiven = root.TryGetProperty("pause_percent", out var p);
        double? pause = null;
        if (pauseGiven && p.ValueKind != JsonValueKind.Null)
        {
            if (p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var d) && d >= 0)
                pause = d;
            else
                problems.Add("pause_percent must be a number of at least 0 or null");
        }
        bool? lifted = root.TryGetProperty("lifted", out var l) && l.ValueKind is JsonValueKind.True or JsonValueKind.False ? l.GetBoolean() : null;
        double? ttl = Number(root, "cache_ttl_ms", problems);
        var opus = new Dictionary<string, double>(StringComparer.Ordinal);
        if (root.TryGetProperty("opus_share", out var o) && o.ValueKind == JsonValueKind.Object)
            foreach (var id in new[] { "five_hour", "seven_day" })
                if (Number(o, id, problems) is { } share)
                    opus[id] = share;
        return problems.Count > 0 ? null : new(windows, sessions, pauseGiven, pause, lifted, opus, ttl);
    }

    private static List<PlanWindow> Windows(JsonElement root, List<string> problems)
    {
        var list = new List<PlanWindow>();
        if (!root.TryGetProperty("windows", out var w) || w.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var x in w.EnumerateArray())
        {
            var id = Text(x, "id");
            var used = Number(x, "used", problems);
            if (id is null || used is null)
            {
                problems.Add("each window needs an id and a numeric used (a fraction)");
                continue;
            }
            list.Add(new(id, used.Value, Number(x, "resets_at", problems)));
        }
        return list;
    }

    private static List<PlanSession> Sessions(JsonElement array, List<string> problems)
    {
        var list = new List<PlanSession>();
        foreach (var x in array.EnumerateArray())
        {
            var id = Text(x, "id");
            if (id is null)
            {
                problems.Add("each session needs an id");
                continue;
            }
            list.Add(new(id, Flag(x, "working"), Flag(x, "has_wait"), Flag(x, "typing"), Number(x, "updated_at", problems) ?? 0));
        }
        return list;
    }

    private static string? Text(JsonElement x, string name) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Flag(JsonElement x, string name) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static double? Number(JsonElement x, string name, List<string> problems)
    {
        if (x.ValueKind != JsonValueKind.Object || !x.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
            return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d))
            return d;
        problems.Add($"{name} must be a number");
        return null;
    }

    private static object Shown(PlanState? s)
    {
        if (s is null)
            return new { level = "ok", reasons = Array.Empty<object>(), updated = (long?)null, start = new { wait = false, why = (string?)null }, urgent_start = new { wait = false, why = (string?)null }, note = "no reading yet: nothing is held" };
        return new
        {
            level = s.Level.ToString().ToLowerInvariant(),
            previous_level = s.Previous.ToString().ToLowerInvariant(),
            reasons = s.Reasons.Select(r => new { rule = r.Rule, detail = r.Detail }),
            projected = new { five_hour = s.ProjectedFiveHour, seven_day = s.ProjectedSevenDay },
            interval_s = s.IntervalSeconds,
            allowance = s.Allowance,
            working = s.Working,
            lifted = s.Lifted,
            pause_percent = s.PausePercent,
            updated = s.UpdatedSeconds,
            age_seconds = s.AgeSeconds,
            start = new { wait = s.Start.Wait, why = s.Start.Why },
            urgent_start = new { wait = s.Urgent.Wait, why = s.Urgent.Why },
        };
    }
}
