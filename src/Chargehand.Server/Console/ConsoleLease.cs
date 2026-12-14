using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace Chargehand.Server;

/// <summary>The claim behind admission. <c>GET /v1/admit</c> only peeks, so several callers asking at once were all told yes. <c>POST /v1/admit/leases</c> asks and, when the answer is yes, takes the claim in
/// the same step: cores (a width the caller is pinned to) and memory, counted for the next asker until <c>DELETE /v1/admit/leases/{id}</c> or until the lease expires without a sign of its holder
/// (<c>POST /v1/admit/leases/{id}/renew</c> is that sign, and carries a fresh <c>rss_mb</c>). Owner only. Answers <c>201</c> with the lease when admitted and <c>200</c> with <c>admit: false</c>, the limit and the
/// room when not; an unknown lease is a <c>404</c> (released, expired or lost with a restart: ask again).</summary>
internal static class ConsoleLease
{
    public static readonly IReadOnlyList<string> Classes = ["interactive", "build", "test", "heavy"];

    public static void Map(WebApplication app, Func<HttpContext, ConsoleContext> context)
    {
        // Block bodies: an expression body would convert to RequestDelegate and answer 200 with no body (see ConsoleRoutes).
        app.MapPost("/v1/admit/leases", async (HttpContext ctx) =>
        {
            return ChargehandServer.OwnerOnly(ctx) ?? await TakeAsync(context(ctx), ctx);
        });
        app.MapGet("/v1/admit/leases", (HttpContext ctx) =>
        {
            return ChargehandServer.OwnerOnly(ctx) ?? Json(new { leases = context(ctx).Runs.Leases.Live().Select(Shown) }, StatusCodes.Status200OK);
        });
        app.MapPost("/v1/admit/leases/{id}/renew", async (HttpContext ctx, string id) =>
        {
            if (ChargehandServer.OwnerOnly(ctx) is { } refused)
                return refused;
            var read = await ReadAsync(ctx);
            if (read.Problem is not null && read.Present)
                return Json(ChargehandServer.Problem(read.Problem), StatusCodes.Status400BadRequest);
            var lease = context(ctx).Runs.Leases.Renew(id, read.Value?.RssMb);
            return lease is null ? HttpResults.NotFound() : Json(Shown(lease), StatusCodes.Status200OK);
        });
        app.MapDelete("/v1/admit/leases/{id}", (HttpContext ctx, string id) =>
        {
            return ChargehandServer.OwnerOnly(ctx) ?? (context(ctx).Runs.Leases.Release(id) ? (IResult)HttpResults.NoContent() : HttpResults.NotFound());
        });
    }

    private static IResult Json(object body, int status) => ChargehandServer.Json(body, status);

    private static object Shown(AdmitLease l) => new
    {
        lease_id = l.Id,
        @class = l.Class,
        holder = l.Holder,
        granted_cores = l.Cores,
        request_mb = l.RequestMb,
        rss_mb = l.RssMb,
        pid = l.Pid,
        acquired_at = l.Acquired,
        expires_at = l.ExpiresAt,
    };

    private static async Task<IResult> TakeAsync(ConsoleContext c, HttpContext ctx)
    {
        var read = await ReadAsync(ctx);
        if (read.Problem is not null || read.Value is not { } ask)
            return Json(ChargehandServer.Problem(read.Problem ?? "the body must be a JSON object"), StatusCodes.Status400BadRequest);
        var store = c.Runs.Leases;
        await store.Claiming.WaitAsync(ctx.RequestAborted);
        try
        {
            var answer = await ConsoleAdmit.BuildAsync(c, ask.Class, null, ctx.RequestAborted, new LeaseAsk(ask.Cores, ask.MinCores, ask.RequestMb));
            if (!answer.Admit)
                return Json(answer, StatusCodes.Status200OK);
            var lease = store.Add(ask.Class, ask.Holder, answer.GrantedCores ?? ask.Cores, answer.RequestMb, ask.RssMb, ask.Pid, store.TtlFor(ask.Class, ask.Ttl));
            return Json(answer with { Leases = answer.Leases + 1, LeasedCores = answer.LeasedCores + lease.Cores, LeasedMb = answer.LeasedMb + lease.PendingMb, LeaseId = lease.Id, ExpiresAt = lease.ExpiresAt },
                StatusCodes.Status201Created);
        }
        finally
        {
            store.Claiming.Release();
        }
    }

    private sealed record Ask(string Class, string? Holder, int Cores, int MinCores, int? RequestMb, int? RssMb, long? Pid, TimeSpan? Ttl);

    private sealed record Read(Ask? Value, string? Problem, bool Present);

    private static async Task<Read> ReadAsync(HttpContext ctx)
    {
        try
        {
            if (ctx.Request.ContentLength is 0 && !ctx.Request.Headers.ContainsKey("Transfer-Encoding"))
                return new(new Ask("interactive", null, 1, 1, null, null, null, null), null, false);
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(null, "the body must be a JSON object", true);
            var kind = Text(root, "class") ?? "interactive";
            if (!Classes.Contains(kind, StringComparer.Ordinal))
                return new(null, $"class must be one of {string.Join(", ", Classes)}", true);
            var problems = new List<string>();
            var cores = Whole(root, "width_cores", problems) ?? 1;
            var min = Whole(root, "min_cores", problems) ?? 1;
            var request = Whole(root, "request_mb", problems);
            var rss = Whole(root, "rss_mb", problems);
            var ttl = Whole(root, "ttl_seconds", problems);
            long? pid = root.TryGetProperty("pid", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out var id) && id > 0 ? id : null;
            if (cores < 1 || min < 1 || min > cores)
                problems.Add("width_cores and min_cores must be at least 1, and min_cores no more than width_cores");
            if (ttl is <= 0)
                problems.Add("ttl_seconds must be above 0");
            return problems.Count > 0 ? new(null, string.Join("; ", problems), true)
                : new(new Ask(kind, Text(root, "holder"), cores, min, request, rss, pid, ttl is { } t ? TimeSpan.FromSeconds(t) : null), null, true);
        }
        catch (JsonException)
        {
            return new(null, "the body is not valid JSON", true);
        }
    }

    private static string? Text(JsonElement root, string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Whole(JsonElement root, string name, List<string> problems)
    {
        if (!root.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
            return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n >= 0)
            return n;
        problems.Add($"{name} must be a whole number of at least 0");
        return null;
    }
}
