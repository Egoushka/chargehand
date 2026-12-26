using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Chargehand.Modules.Runners.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace Chargehand.Server;

/// <summary>The claim behind admission. <c>GET /v1/admit</c> only peeks, so several callers asking at once were all told yes. <c>POST /v1/admit/leases</c> asks and, when the answer is yes, takes the claim in
/// the same step: cores (a width the caller is pinned to) and memory, counted for the next asker until <c>DELETE /v1/admit/leases/{id}</c> or until the lease expires without a sign of its holder
/// (<c>POST /v1/admit/leases/{id}/renew</c> is that sign, and carries a fresh <c>rss_mb</c>). Owner only. Answers <c>201</c> with the lease when admitted and <c>200</c> with <c>admit: false</c>, the limit and the
/// room when not; an unknown lease is a <c>404</c> (released, expired or lost with a restart).
/// A holder whose renewal gets that <c>404</c> while its run goes on restores the lease: <c>PUT /v1/admit/leases/{id}</c> with the fields of its ask, the granted width and <c>running_seconds</c>. It is taken back
/// and counted even on a full box. For a short time after a start, so that holders come back first, a new <c>heavy</c> ask is refused (limit <c>restart</c>); a lease inside a held one is not.
/// A <c>heavy</c> ask with <c>lane: "landing"</c> and the landing key (<c>lane_key</c>) goes first: while one refused for cores still asks, other heavy asks outside a lease are refused.
/// One that says <c>ahead: true</c> checks a change before its turn: a free landing slot goes to the waiting checks without it first, oldest first.
/// A heavy ask may name its <c>session</c>: the session gets the whole box while no other waits and an equal share while one does (<see cref="LeaseShare"/>, limit <c>share</c>).</summary>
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
        app.MapPut("/v1/admit/leases/{id}", async (HttpContext ctx, string id) =>
        {
            return ChargehandServer.OwnerOnly(ctx) ?? await RestoreAsync(context(ctx), ctx, id);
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
        parent_lease_id = l.ParentId,
        session = l.Session,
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
            if (ask.ParentId is not null)
                return TakeInside(c, ask);
            var claims = ask is { Class: ConsoleAdmit.HeavyClass, Lane: LandingLane };
            var ignored = claims ? LaneRefusal(c, ask.LaneKey) : null;
            var landing = claims && ignored is null ? ask.Holder ?? LandingLane : null;
            var answer = await ConsoleAdmit.BuildAsync(c, ask.Class, null, ctx.RequestAborted, new LeaseAsk(ask.Cores, ask.MinCores, ask.RequestMb, ask.Cgroup, landing is not null, ask.Session, landing ?? "", ask.Ahead));
            if (ask.Class == ConsoleAdmit.HeavyClass && store.HeldSeconds is > 0 and var held)
            {
                // A landing held by the start of the server keeps its place: it still goes first when the hold ends.
                if (landing is not null && !(ask.MinCores > answer.Host?.Cpus))
                    store.LandingWaits(landing, ask.Ahead);
                return Json(answer with { Admit = false, Limit = "restart", Detail = Restarted(held), GrantedCores = null }, StatusCodes.Status200OK);
            }
            var waiter = ask.Class == ConsoleAdmit.HeavyClass && landing is null ? ask.Session : null;
            if (ignored is not null)
            {
                // Said, not silent: a landing held by the rules of every other ask looks like any wait otherwise.
                answer = answer with { LaneIgnored = ignored, Detail = answer.Admit ? answer.Detail : $"{answer.Detail}; {ignored}" };
                if (store.FirstInAWhile(ignored))
                    Console.Error.WriteLine($"chargehand serve: {ignored}");
            }
            if (!answer.Admit)
            {
                // A wait for a slot or for cores keeps the landing's place; only one for cores is held against other runs, which do not lift a halt or a memory limit of its own cgroup.
                if (landing is not null && answer.Limit is "cpu" or "capacity" && !(ask.MinCores > answer.Host?.Cpus))
                    store.LandingWaits(landing, ask.Ahead, forCores: answer.Limit == "cpu");
                else if (landing is not null)
                    store.LandingDone(landing);
                // Only a wait for cores that can end holds the others to their share; a session held to its own share asks nothing of them.
                if (waiter is not null && answer.Limit == "cpu" && !(ask.MinCores > answer.Host?.Cpus))
                    store.SessionWaits(waiter, ask.Holder);
                else if (waiter is not null)
                    store.SessionServed(waiter, ask.Holder);
                return Json(answer, StatusCodes.Status200OK);
            }
            if (landing is not null)
                store.LandingDone(landing);
            else if (ask.Class == ConsoleAdmit.HeavyClass && store.WaitingLandings() is > 0 and var ahead)
            {
                if (waiter is not null)
                    store.SessionWaits(waiter, ask.Holder);
                return Json(answer with { Admit = false, Limit = "cpu", Detail = $"{ahead} landing(s) wait for cores and go first", GrantedCores = null }, StatusCodes.Status200OK);
            }
            if (waiter is not null)
                store.SessionServed(waiter, ask.Holder);
            var lease = store.Add(ask.Class, ask.Holder, answer.GrantedCores ?? ask.Cores, answer.RequestMb, ask.RssMb, ask.Pid, store.TtlFor(ask.Class, ask.Ttl), inCgroup: ask.Cgroup is not null, landing: landing is not null, session: ask.Session);
            return Json(answer with { Leases = answer.Leases + 1, LeasedCores = answer.LeasedCores + lease.Cores, LeasedMb = answer.LeasedMb + lease.PendingMb, LeaseId = lease.Id, ExpiresAt = lease.ExpiresAt },
                StatusCodes.Status201Created);
        }
        finally
        {
            store.Claiming.Release();
        }
    }

    private static async Task<IResult> RestoreAsync(ConsoleContext c, HttpContext ctx, string id)
    {
        var read = await ReadAsync(ctx);
        if (read.Problem is not null || read.Value is not { } ask)
            return Json(ChargehandServer.Problem(read.Problem ?? "the body must be a JSON object"), StatusCodes.Status400BadRequest);
        if (id.Length != 16 || !id.All(char.IsAsciiHexDigitLower))
            return Json(ChargehandServer.Problem("a restored lease keeps its id: 16 lowercase hex characters"), StatusCodes.Status400BadRequest);
        if (ask.RunningSeconds is not { } running)
            return Json(ChargehandServer.Problem("running_seconds says how long the run has held its lease"), StatusCodes.Status400BadRequest);
        var store = c.Runs.Leases;
        await store.Claiming.WaitAsync(ctx.RequestAborted);
        try
        {
            var landing = ask is { Class: ConsoleAdmit.HeavyClass, Lane: LandingLane } && LaneRefusal(c, ask.LaneKey) is null;
            var requestMb = ask.RequestMb ?? (ask.ParentId is null ? (c.Profile?.Driven?.Admission ?? new()).DefaultRequestMb : 0);
            var now = store.Now;
            // The start it had, not this moment: a young lease is charged in full beside the CPU time it already shows.
            return Json(Shown(store.Restore(new AdmitLease(id, ask.Class, ask.Holder, ask.Cores, requestMb, ask.RssMb, ask.Pid, now - TimeSpan.FromSeconds(running), now,
                store.TtlFor(ask.Class, ask.Ttl), ask.ParentId, ask.Cgroup is not null, landing, ask.Session))), StatusCodes.Status200OK);
        }
        finally
        {
            store.Claiming.Release();
        }
    }

    private static string Restarted(int seconds) => $"the server has just started: running holders restore their leases first, {seconds} s left";

    /// <summary>A lease inside another: it runs on cores the parent already holds, so the box is not asked again. It gets what is left of the parent's width after the leases already taken inside it, and is refused
    /// (<c>cpu</c>, with the parent's figures) when that is less than its minimum. An unknown parent (released, expired, lost with a restart) is a <c>404</c>: the caller asks the box again.</summary>
    private static IResult TakeInside(ConsoleContext c, Ask ask)
    {
        var store = c.Runs.Leases;
        var live = store.Live();
        if (live.FirstOrDefault(l => l.Id == ask.ParentId) is not { } parent)
            return ask.Class == ConsoleAdmit.HeavyClass && store.HeldSeconds is > 0 and var wait
                ? Json(new { admit = false, limit = "restart", detail = Restarted(wait), retry_after_seconds = wait }, StatusCodes.Status200OK)
                : Json(ChargehandServer.Problem($"parent lease {ask.ParentId} is not held: released, expired, or lost with a restart"), StatusCodes.Status404NotFound);
        var siblings = live.Where(l => l.ParentId == parent.Id).ToList();
        var held = siblings.Sum(l => l.Cores);
        var room = Math.Max(0, parent.Cores - held);
        var running = c.Runs.Running;
        var requestMb = ask.RequestMb ?? 0;
        AdmitBody Answer(bool admit, string limit, string? detail, int? granted = null, AdmitLease? lease = null, int? retry = null, string? bound = null, long? cgroupRoom = null) => new(admit, limit, detail, running, ask.Class, requestMb, null, live.Count(l => l.ParentId is null), 0, 0,
            room, granted, lease?.Id, lease?.ExpiresAt, "parent", ParentLeaseId: parent.Id, RetryAfterSeconds: retry, Bound: bound, CgroupRoomMb: cgroupRoom);
        if (c.Runs.Halted)
            return Json(Answer(false, "halt", RunService.HaltedMessage), StatusCodes.Status200OK);
        var wanted = Math.Max(ask.Cores, ask.MinCores);
        if (room < ask.MinCores)
        {
            var lapse = siblings.Min(l => l.ExpiresAt) - store.Now;
            return Json(Answer(false, "cpu", $"the parent lease holds {parent.Cores} cores and {held} are taken inside it by {siblings.Count} lease(s), {ask.MinCores} asked; a caller running inside one of them asks under that lease",
                retry: (int)Math.Ceiling(Math.Max(0, lapse.TotalSeconds))), StatusCodes.Status200OK);
        }
        var granted = Math.Min(wanted, room);
        // The parent's cores are the box's already; its memory is the caller's container's, so a child lease asks the container the same question a top lease does.
        var reserveMb = (c.Profile?.Driven?.Admission ?? new DrivenAdmission()).ReserveMb;
        long? cgroupRoom = ask.Cgroup?.RoomMb(reserveMb, live.Where(l => l.InCgroup).Sum(l => l.PendingMb));
        if (cgroupRoom is { } left && left < requestMb)
            return Json(Answer(false, "memory", $"the caller's cgroup has {left} MiB left of its maximum after the {reserveMb} MiB reserve, what it uses and what its leases still grow into, {requestMb} MiB asked", bound: "cgroup", cgroupRoom: cgroupRoom), StatusCodes.Status200OK);
        var lease = store.Add(ask.Class, ask.Holder, granted, requestMb, ask.RssMb, ask.Pid, store.TtlFor(ask.Class, ask.Ttl), parent.Id, inCgroup: ask.Cgroup is not null, session: ask.Session);
        return Json(Answer(true, "none", null, granted, lease, cgroupRoom: cgroupRoom), StatusCodes.Status201Created);
    }

    /// <summary>The <c>lane</c> of a heavy ask that checks a change on its way to main: it goes ahead of the other heavy asks.</summary>
    private const string LandingLane = "landing";

    /// <summary>The landing lane is not the caller's word: only one that can read the key file may claim it, and that file is mounted where the landing service runs. No file, no lane.
    /// The limit of this guard: a landing's check runs the branch's own code in that container, so that code can read the key and claim the lane for itself. It keeps other sessions and runs out, not a landed branch.</summary>
    /// <returns>Why the claim is not honoured, holding no part of either key; null when it is.</returns>
    private static string? LaneRefusal(ConsoleContext c, string? offered)
    {
        const string Ignored = "landing lane ignored: ";
        if (c.Profile?.Driven?.Admission?.LandingKeyFile is not { } path)
            return Ignored + "driven.admission.landing_key_file is not set";
        string held;
        try
        {
            held = File.ReadAllText(path).Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Ignored + "the landing key file cannot be read";
        }
        if (held.Length == 0)
            return Ignored + "the landing key file is empty";
        if (offered is null)
            return Ignored + "the ask carries no lane_key";
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(offered), Encoding.UTF8.GetBytes(held)) ? null : Ignored + "the lane_key does not match";
    }

    private sealed record Ask(string Class, string? Holder, int Cores, int MinCores, int? RequestMb, int? RssMb, long? Pid, TimeSpan? Ttl, string? ParentId = null, CgroupReading? Cgroup = null, string? Lane = null, string? LaneKey = null, string? Session = null, int? RunningSeconds = null, bool Ahead = false);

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
            var running = Whole(root, "running_seconds", problems);
            long? pid = root.TryGetProperty("pid", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out var id) && id > 0 ? id : null;
            if (cores < 1 || min < 1 || min > cores)
                problems.Add("width_cores and min_cores must be at least 1, and min_cores no more than width_cores");
            if (ttl is <= 0)
                problems.Add("ttl_seconds must be above 0");
            if (Text(root, "session") is { Length: > 128 })
                problems.Add("session must be at most 128 characters");
            var cgroup = CgroupReading.Read(root, problems);
            return problems.Count > 0 ? new(null, string.Join("; ", problems), true)
                : new(new Ask(kind, Text(root, "holder"), cores, min, request, rss, pid, ttl is { } t ? TimeSpan.FromSeconds(t) : null, Text(root, "parent_lease_id"), cgroup, Text(root, "lane"), Text(root, "lane_key"), Text(root, "session") is { Length: > 0 } session ? session : null, running, root.TryGetProperty("ahead", out var a) && a.ValueKind == JsonValueKind.True), null, true);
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
