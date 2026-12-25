using System.Text.Json;
using Chargehand.Modules.Pool.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Chargehand.Server;

/// <summary>
/// The pool's answers (ADR 0114), owner only. <c>GET /v1/pool/answers</c> is what still has to reach the session that asked; whoever delivers them says so with
/// <c>POST /v1/pool/answers/{job}/ack</c>, and until then each is offered again. <c>GET /v1/pool/answers/{id}</c> reads one by job id or item key, delivered or not.
/// </summary>
internal static class ConsolePoolAnswers
{
    // derive: a delivery pass takes what it finds; more than this many unread answers means nothing is delivering, and the newest matter most.
    private const int Pending = 100;

    public static void Map(WebApplication app)
    {
        app.MapGet("/v1/pool/answers", async (HttpContext ctx) =>
        {
            if (ConsolePoolRead.Refuse(ctx) is { } refused)
                return refused;
            if (ctx.RequestServices.GetService<TaskPool>() is not { } pool)
                return Missing("the pool is off (http.pool)");
            var answers = await pool.PendingAnswersAsync(Pending, ctx.RequestAborted).ConfigureAwait(false);
            return ChargehandServer.Json(new { answers = answers.Select(Row).ToArray() }, StatusCodes.Status200OK);
        });

        app.MapGet("/v1/pool/answers/{id}", async (HttpContext ctx, string id) =>
        {
            if (ConsolePoolRead.Refuse(ctx) is { } refused)
                return refused;
            if (ctx.RequestServices.GetService<TaskPool>() is not { } pool)
                return Missing("the pool is off (http.pool)");
            return await pool.AnswerAsync(id, ctx.RequestAborted).ConfigureAwait(false) is { } answer
                ? ChargehandServer.Json(Row(answer), StatusCodes.Status200OK)
                : Missing("no such job");
        });

        app.MapPost("/v1/pool/answers/{job}/ack", async (HttpContext ctx, string job) =>
        {
            if (ConsolePoolRead.Refuse(ctx) is { } refused)
                return refused;
            if (ctx.RequestServices.GetService<TaskPool>() is not { } pool)
                return Missing("the pool is off (http.pool)");
            string? replyTo, via;
            try
            {
                using var document = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted).ConfigureAwait(false);
                (replyTo, via) = (Text(document.RootElement, "reply_to"), Text(document.RootElement, "via"));
            }
            catch (JsonException)
            {
                (replyTo, via) = (null, null);
            }
            if (replyTo is null || via is not ("session" or "board" or "kept"))
                return ChargehandServer.Json(ChargehandServer.Problem("invalid: reply_to is a string and via is session, board or kept"), StatusCodes.Status400BadRequest);
            return await pool.AcknowledgeAnswerAsync(job, replyTo, via, ctx.RequestAborted).ConfigureAwait(false)
                ? ChargehandServer.Json(new { job, reply_to = replyTo, via }, StatusCodes.Status200OK)
                : Missing("no answer of that job is owed to that session");
        });
    }

    private static string? Text(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static IResult Missing(string why) => ChargehandServer.Json(ChargehandServer.Problem(why), StatusCodes.Status404NotFound);

    /// <summary>One answer, the same shape on every door. What was measured sits under <c>actual</c>, so a forecast with the same names can sit beside it (ADR 0114).</summary>
    internal static object Row(PoolAnswer a) => new
    {
        id = a.Id,
        job = a.Job,
        reply_to = a.ReplyTo,
        item = a.Item,
        state = JobMachine.Text(a.State),
        ended = a.Ended,
        repository = a.Repository,
        goal = a.Goal,
        ask = a.Ask,
        area = a.Area,
        priority = a.Priority,
        reason = a.Reason,
        summary = a.Summary,
        url = a.Url,
        actual = new { tokens = a.Tokens, items = a.Items, seconds = a.Seconds },
        updated_at = a.UpdatedAt,
        links = a.Links.Select(l => new { kind = l.Kind, value = l.Value }).ToArray(),
    };
}
