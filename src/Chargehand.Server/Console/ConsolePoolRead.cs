using System.Globalization;
using Chargehand.Kernel;
using Chargehand.Modules.Pool.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Chargehand.Server;

/// <summary>
/// The queue's read side, next to <c>POST /v1/pool/items</c> (ADR 0099): <c>GET /v1/pool/items</c> is the whole line (open items with state, place and holder, the items
/// finished since a time, and the live workers) so a client's /pool view has one source, and <c>GET /v1/pool/triage</c> is the queue grouped for sorting out (ADR 0111), and <c>GET /v1/pool/items/{key}</c> is one item with a <c>finished</c> flag and
/// <c>done_at</c>, so a waiter learns that its task ended by asking; with <c>?body=1</c> the answer is <c>{item, body}</c>, the item and the body it was enqueued with, so a client that restarts can take its own queued items up again. Owner only; a run token reaches nothing here.
/// </summary>
internal static class ConsolePoolRead
{
    public static void Map(WebApplication app)
    {
        MapJob(app);
        app.MapGet("/v1/pool/items", async (HttpContext ctx) =>
        {
            if (Refuse(ctx) is { } refused)
                return refused;
            if (ctx.RequestServices.GetService<TaskPool>() is not { } pool)
                return ChargehandServer.Json(ChargehandServer.Problem("the pool is off (http.pool)"), StatusCodes.Status404NotFound);
            var now = pool.Now;
            // derive: "done" is what finished today (UTC midnight) unless the caller names its own start with done_since, so no count or age is fixed here.
            var since = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
            if (ctx.Request.Query["done_since"] is { Count: > 0 } asked && !string.IsNullOrEmpty(asked[0]))
            {
                if (!DateTimeOffset.TryParse(asked[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out since))
                    return ChargehandServer.Json(ChargehandServer.Problem("done_since is an ISO 8601 time"), StatusCodes.Status400BadRequest);
            }
            var items = await pool.OpenAndDoneSinceAsync(since, ctx.RequestAborted).ConfigureAwait(false);
            var sessions = await pool.SessionsAsync(items.Select(i => i.Key).ToList(), ctx.RequestAborted).ConfigureAwait(false);
            var links = await pool.LinksAsync(since, ctx.RequestAborted).ConfigureAwait(false);
            var places = new Dictionary<(string, string), int>();
            var queue = new List<object>();
            var done = new List<object>();
            foreach (var item in items)
            {
                var place = 0;
                if (item is { Status: PoolStatus.Queued, Kind: null })
                {
                    var scope = (item.Repository, item.Area);
                    places[scope] = place = places.GetValueOrDefault(scope) + 1;
                }
                (item.Status is PoolStatus.Done or PoolStatus.Cancelled ? done : queue).Add(Row(item, place, sessions.GetValueOrDefault(item.Key), links.GetValueOrDefault(item.Key)));
            }
            done.Reverse();
            var held = ctx.RequestServices.GetRequiredService<RunService>().Held;
            var (workers, finishing, carried) = await ConsolePoolLine.WorkersAsync(pool, items, held, ctx.RequestAborted).ConfigureAwait(false);
            var quiet = ctx.RequestServices.GetService<PoolQuiet>()?.Line;
            return ChargehandServer.Json(new
            {
                at = now,
                queue,
                done,
                workers,
                finishing,
                others = (ctx.RequestServices.GetService<PoolOtherRuns>()?.Read(held, carried) ?? []).Select(ConsolePoolLine.Row),
                // What the last try of a scope was told; the item's own `reason` names only the check.
                holds = pool.Holds.Select(h => new { repository = h.Scope.Repository, area = h.Scope.Area, check = h.Check, detail = Redaction.Scrub(h.Detail), every = h.Every, at = h.At }),
                quiet = quiet is null ? null : new { quiet_seconds = quiet.QuietSeconds, stuck_seconds = quiet.StuckSeconds, samples = quiet.Samples },
            }, StatusCodes.Status200OK);
        });
        // The queue sorted out for a person: by repository and area with count, oldest age and repeated titles, and whether the window throttle holds and why, with the window's share left, source and reset, the workers running with their age, and the scope that starts next.
        app.MapGet("/v1/pool/triage", async (HttpContext ctx) =>
        {
            if (Refuse(ctx) is { } refused)
                return refused;
            if (ctx.RequestServices.GetService<TaskPool>() is not { } pool)
                return ChargehandServer.Json(ChargehandServer.Problem("the pool is off (http.pool)"), StatusCodes.Status404NotFound);
            var now = pool.Now;
            var items = await pool.OpenAndDoneSinceAsync(DateTimeOffset.MaxValue, ctx.RequestAborted).ConfigureAwait(false);
            var report = PoolTriage.Build(items, now);
            var window = ctx.RequestServices.GetService<PoolWindowCheck>();
            var idle = window is null ? null : await PoolIdle.BuildAsync(window, items, await pool.AllLiveWorkersAsync(ctx.RequestAborted).ConfigureAwait(false),
                await pool.StartableAsync(ctx.RequestAborted).ConfigureAwait(false), report.Holds, now, ctx.RequestAborted).ConfigureAwait(false);
            var why = idle?.Why;
            return ChargehandServer.Json(new
            {
                at = now,
                queued = report.Queued,
                groups = report.Groups.Select(g => new
                {
                    repository = g.Repository,
                    area = g.Area,
                    count = g.Count,
                    oldest_enqueued_at = g.Oldest,
                    oldest_age_seconds = (long)g.OldestAge.TotalSeconds,
                    duplicate_titles = g.Duplicates.Select(d => new { title = d.Title, count = d.Count }),
                }),
                holds = report.Holds.Select(h => new { check = h.Check, count = h.Count }),
                window = new
                {
                    holding = why is not null,
                    why,
                    held = report.Holds.Where(h => h.Check == window?.Name).Sum(h => h.Count),
                    source = idle?.Window?.Window,
                    left = idle?.Window?.Headroom,
                    resets_at = idle?.Window?.ResetsAt,
                    allowed_workers = idle?.Window?.Allowed,
                    burn_per_worker_hour = idle?.Window?.BurnPerWorkerHour,
                },
                idle = idle is null ? null : new
                {
                    reason = idle.Reason,
                    running = idle.Running.Select(w => new { repository = w.Scope.Repository, area = w.Scope.Area, age_seconds = (long)w.Age.TotalSeconds }),
                    next = idle.Next is { } n ? new { repository = n.Scope.Repository, area = n.Scope.Area, key = $"{n.Scope.Repository}/{n.Scope.Area}", priority = n.Priority } : null,
                },
            }, StatusCodes.Status200OK);
        });

        app.MapGet("/v1/pool/items/{key}", async (HttpContext ctx, string key) =>
        {
            if (Refuse(ctx) is { } refused)
                return refused;
            if (ctx.RequestServices.GetService<TaskPool>() is not { } pool)
                return ChargehandServer.Json(ChargehandServer.Problem("the pool is off (http.pool)"), StatusCodes.Status404NotFound);
            if (await pool.ItemAsync(key, ctx.RequestAborted).ConfigureAwait(false) is not { } item)
                return ChargehandServer.Json(ChargehandServer.Problem("no such item"), StatusCodes.Status404NotFound);
            var session = (await pool.SessionsAsync([key], ctx.RequestAborted).ConfigureAwait(false)).GetValueOrDefault(key);
            var position = await pool.PositionAsync(item, ctx.RequestAborted).ConfigureAwait(false);
            // The body is the task's own words: only the caller that asks for it by name gets it, so the line and a waiter's poll stay small.
            return ctx.Request.Query["body"] == "1"
                ? ChargehandServer.Json(new { item = Row(item, position, session), body = item.Body }, StatusCodes.Status200OK)
                : ChargehandServer.Json(Row(item, position, session), StatusCodes.Status200OK);
        });
    }

    /// <summary><c>GET /v1/pool/jobs/{id}</c>: one ask's envelope (<c>job/v1</c>, ADR 0113) with its links and state changes.</summary>
    private static void MapJob(WebApplication app) =>
        app.MapGet("/v1/pool/jobs/{id}", async (HttpContext ctx, string id) =>
        {
            if (Refuse(ctx) is { } refused)
                return refused;
            if (ctx.RequestServices.GetService<TaskPool>() is not { } pool)
                return ChargehandServer.Json(ChargehandServer.Problem("the pool is off (http.pool)"), StatusCodes.Status404NotFound);
            if (await pool.JobAsync(id, ctx.RequestAborted).ConfigureAwait(false) is not { } job)
                return ChargehandServer.Json(ChargehandServer.Problem("no such job"), StatusCodes.Status404NotFound);
            var events = await pool.JobEventsAsync(id, ctx.RequestAborted).ConfigureAwait(false);
            return ChargehandServer.Json(new
            {
                contract_version = "job/v1",
                id = job.Id,
                source = job.Source,
                ask = job.Ask,
                repository = job.Repository,
                goal = job.Goal,
                acceptance = job.Acceptance,
                state = JobMachine.Text(job.State),
                reason = job.Reason,
                created_at = job.CreatedAt,
                updated_at = job.UpdatedAt,
                links = job.Links.Select(l => new { kind = l.Kind, value = l.Value, at = l.At }),
                history = events.Select(e => new { from = e.From is { } from ? JobMachine.Text(from) : null, to = JobMachine.Text(e.To), item = e.Item, at = e.At }),
            }, StatusCodes.Status200OK);
        });

    internal static IResult? Refuse(HttpContext ctx) =>
        ChargehandServer.OwnerOnly(ctx) is { } refused ? refused
        : ctx.Items.ContainsKey(Chargehand.Modules.Accounts.Api.RunScope.ItemKey)
            ? ChargehandServer.Json(ChargehandServer.Problem("forbidden: only the owner reads the pool"), StatusCodes.Status403Forbidden)
            : null;

    /// <summary>The item without its body; <c>position</c> is the place among the scope's queued items (1 = next) and 0 for any other state; <c>session</c> is the one a caller recorded with <c>PUT /v1/pool/items/{key}/session</c>; the line adds <c>run_id</c> and <c>opened</c>, the batch that carried it and the pull request (<c>owner/name#number</c>) that batch opened.</summary>
    private static object Row(PoolItem i, int position, string? session, PoolItemLinks? links = null) => new
    {
        key = i.Key,
        source = i.Source,
        repository = i.Repository,
        area = i.Area,
        title = i.Title,
        priority = i.Priority,
        pull_request = i.PullRequest,
        state = i.Status.ToString().ToLowerInvariant(),
        position,
        worker = i.Worker,
        session,
        run_id = links?.Run,
        opened = links?.PullRequest,
        kind = i.Kind,
        reason = i.Reason,
        enqueued_at = i.EnqueuedAt,
        claimed_at = i.ClaimedAt,
        done_at = i.DoneAt,
        finished = i.Status is PoolStatus.Done or PoolStatus.Cancelled,
    };
}
