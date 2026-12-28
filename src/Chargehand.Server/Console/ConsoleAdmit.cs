using System.Globalization;
using Chargehand.Kernel;
using Chargehand.Modules.Runners.Api;

namespace Chargehand.Server;

/// <summary>What <c>GET /v1/admit</c> answers, in the shape of the homelab capacity governor so a caller that asked that one points at chargehand unchanged. <paramref name="Limit"/>: <c>none</c>, <c>cpu</c>, <c>memory</c>, <c>capacity</c>, <c>share</c> (the session has its fair share while another waits) or <c>halt</c>.</summary>
/// <param name="Leases">Claims held on the box by callers that took a lease (<c>POST /v1/admit/leases</c>); each counts against the room until released or expired.</param>
/// <param name="RoomCores">Cores nobody uses. From the CPU time the host measured (<paramref name="RoomFrom"/> <c>measured</c>): the cores idle over the window less the part of each lease not yet visible in it, so work that holds no lease
/// counts too. From the claims alone (<c>leases</c>, when the host gives no CPU time): its cores less the runs this server started and the cores leased. Null when the host does not say how many cores it has.</param>
/// <param name="GrantedCores">On a lease: the width the caller is pinned to.</param>
/// <param name="RoomFrom"><c>measured</c>, <c>leases</c>, or <c>none</c>.</param>
/// <param name="FreeCores">Measured: the cores idle (idle, iowait and nice time) over the window.</param>
/// <param name="UnseenCores">Measured: cores of leases that the window cannot show yet, <c>width * (1 - age / window)</c> for each lease younger than it.</param>
/// <param name="WindowSeconds">Measured: how long the CPU window is.</param>
/// <param name="RetryAfterSeconds">On a refusal inside a parent: seconds until the earliest lease holding its width lapses, if its holder stops renewing it; a caller that renews it itself is not waiting on a clock.</param>
/// <param name="ParentLeaseId">On a lease taken inside another: that one; it asked against its parent's cores and not the box's.</param>
/// <param name="Bound">On a refusal: which bound refused, on a memory refusal, <c>host</c> (the box's own reading) or <c>cgroup</c> (the reading the caller sent for its own container).</param>
/// <param name="CgroupRoomMb">When the caller sent a cgroup reading: MiB left in it before this request, its maximum less the reserve, what it uses and what the leases taken against it still have to grow into.</param>
public sealed record AdmitBody(bool Admit, string Limit, string? Detail, int Running, string? Class, int RequestMb, HostBody? Host, int Leases = 0, int LeasedCores = 0, int LeasedMb = 0, int? RoomCores = null,
    int? GrantedCores = null, string? LeaseId = null, DateTimeOffset? ExpiresAt = null, string? RoomFrom = null, double? FreeCores = null, double? UnseenCores = null, double? WindowSeconds = null, string? ParentLeaseId = null, string? Bound = null, long? CgroupRoomMb = null, int? RetryAfterSeconds = null, string? LaneIgnored = null, int? ShareCores = null);

/// <summary>The room on the box and how it was worked out.</summary>
internal sealed record RoomReading(int? Cores, string From, double? Free = null, double? Unseen = null, double? Window = null, double? Idle = null)
{
    public string Detail(int? cpus, int leasedCores, int running) => From == "measured"
        ? $"{Cores} cores free of {cpus}: {Free:0.#} idle over {Window:0.#}s, {Unseen:0.#} held by leases the CPU time does not show yet"
        : $"{Cores} cores free of {cpus}: {leasedCores} leased, {running} runs started";
}

/// <summary>What a caller wants from a lease: a width in cores (at least <paramref name="MinCores"/> or it is refused) and, when it knows, its memory request in MiB.</summary>
/// <param name="Landing">It checks a change on its way to main (a <c>heavy</c> ask with <c>lane: "landing"</c>).</param>
/// <param name="Holder">Who asks; what a waiting landing check is known by.</param>
/// <param name="Ahead">The landing check runs before its change is at the front of its queue.</param>
/// <param name="Session">The agent session that asks: its heavy leases together keep to a fair share while another session waits.</param>
internal sealed record LeaseAsk(int Cores, int MinCores, int? RequestMb, CgroupReading? Cgroup = null, bool Landing = false, string? Session = null, string Holder = "", bool Ahead = false);

/// <summary>One answer to "may one more agent start on this box now?" from the live probes chargehand already uses to admit its own runs (ADR 0099, 0103), so a second implementation of admission is not needed. It peeks: nothing is counted as started.</summary>
internal static class ConsoleAdmit
{
    public static async Task<AdmitBody> BuildAsync(ConsoleContext c, string? kind, long? requestBytes, CancellationToken ct, LeaseAsk? ask = null)
    {
        var settings = c.Profile?.Driven?.Admission ?? new DrivenAdmission();
        var requestMb = requestBytes is > 0 ? (int)Math.Min(int.MaxValue, (requestBytes.Value + 1_048_575) / 1_048_576)
            : ask?.RequestMb ?? (kind is null ? null : c.Runs.Leases.MeasuredMb(kind)) ?? settings.DefaultRequestMb;
        var source = c.Driven?.Host ?? new HostProbe();
        var snapshot = await ReadAsync(source, ct);
        var host = snapshot is null ? null : new HostBody(snapshot.AvailableMb, snapshot.TotalMb, snapshot.SwapTotalMb, snapshot.SwapFreeMb, snapshot.Load1, snapshot.Cpus, snapshot.AvailableMb - settings.ReserveMb, settings.ReserveMb, settings.MaxLoadPerCpu);
        var running = c.Runs.Running;
        var live = c.Runs.Leases.Live();
        // A lease taken inside another is part of that one's claim: only the outer ones count against the box.
        var leases = live.Where(l => l.ParentId is null).ToList();
        var (leasedCores, leasedMb) = (leases.Sum(l => l.Cores), leases.Sum(l => l.PendingMb));
        // A run that asks for cores goes by what the CPU does now, not by the load average: that counts every thread that waits, stays above two per processor long after cores are free, and held test runs and
        // landings back while the box had room. A session start (class interactive), and a host that cannot say its CPU time and pressure, keep the load rule. A landing's check (byCores) has rules of its own on top.
        var byCpu = ask is not null && kind != "interactive" && snapshot is { CpuPressureAvg60: not null, Cpu: not null, Cpus: > 0 };
        var byCores = byCpu && ask!.Landing;
        var measure = await RoomAsync(c, source, snapshot, leases, running, leasedCores, ct);
        var checks = leases.Count(l => l.Landing);
        var slotWidth = Math.Max(1, (snapshot?.Cpus ?? 0) / (2 * LandingSlots));
        // The only landing check never waits for the CPU: niced builds alone can hold the pressure up and every core busy for hours, and then nothing at all lands. Its slot bounds it.
        var only = byCores && checks == 0;
        if (only)
            measure = measure with { Cores = Math.Max(slotWidth, IdleRoom(c, snapshot!.Cpus!.Value, leases, measure).Cores ?? 0) };
        else if (byCores)
            measure = IdleRoom(c, snapshot!.Cpus!.Value, leases, measure);
        var room = measure.Cores;
        long? cgroupRoom = ask?.Cgroup is { } reading ? reading.RoomMb(settings.ReserveMb, leases.Where(l => l.InCgroup).Sum(l => l.PendingMb)) : null;
        AdmitBody Refuse(string limit, string? detail, string? bound = null) => Shown(new(false, limit, detail, running, kind, requestMb, host, leases.Count, leasedCores, leasedMb, room, Bound: bound, CgroupRoomMb: cgroupRoom), measure);
        if (c.Runs.Halted)
            return Refuse("halt", RunService.HaltedMessage);
        if (!byCpu)
        {
            var load = await c.Runs.PeekAsync(ct);
            if (!load.Admit)
                return Refuse(load.Detail?.StartsWith("load", StringComparison.Ordinal) == true ? "cpu" : "capacity", load.Detail);
        }
        // The server's own probe reads its load too, so only the operator's ceiling is kept of it.
        else if (!byCores && c.Runs.CeilingReached is { } ceiling)
            return Refuse("capacity", ceiling);
        using var admission = new HostAdmission(new HostProbe(), byCpu ? settings with { MaxLoadPerCpu = null } : settings);
        // The walled slice holds session containers only: a lease asks for work outside it, so a full slice refuses no lease.
        var fit = admission.Assess(snapshot is null ? null : snapshot with { SliceFreeMb = null }, requestMb);
        if (!fit.Fits)
        {
            var memory = fit.Detail?.Contains("memory", StringComparison.Ordinal) == true;
            return Refuse(memory ? "memory" : "cpu", fit.Detail, memory ? "host" : null);
        }
        // A landing that names a wider minimum than its slot starts narrower: refused, it would ask for the same width for ever.
        var wantCores = byCores ? Math.Min(Math.Max(1, ask!.MinCores), slotWidth) : Math.Max(1, ask?.MinCores ?? 1);
        if (byCpu && !only && snapshot!.CpuPressureAvg60 >= settings.MaxLandingCpuPressure)
            return Refuse("cpu", string.Create(CultureInfo.InvariantCulture, $"CPU pressure {snapshot.CpuPressureAvg60:0.#} % of the last minute, {(byCores ? "a second landing check" : "a run")} waits at {settings.MaxLandingCpuPressure:0.#} %"));
        // "capacity", not "cpu": a landing that waits for a slot holds nothing back from the other asks.
        if (byCores && checks >= LandingSlots)
            return Refuse("capacity", $"{checks} landing checks run, {LandingSlots} at once");
        // A free slot goes to the checks at the front of their queue, oldest first; a check run ahead of its turn takes one only when none of those waits.
        if (byCores && c.Runs.Leases.FrontLandingsBefore(ask!.Holder, ask.Ahead) is > 0 and var first && (ask.Ahead || first >= LandingSlots - checks))
            return Refuse("capacity", $"{first} landing check(s) at the front of their queue wait and go first");
        if (room is null && leases.Count > 0)
            return Refuse("cpu", "no host reading: one lease at a time");
        if (room < wantCores)
            return Refuse("cpu", measure.Detail(snapshot?.Cpus, leasedCores, running));
        // The measured room sees only CPU already burning: a lease whose processes have not started work shows as idle once the window has passed it, so a queue of heavy asks would each be told the whole box.
        // Heavy leases are therefore also bounded by the grants themselves: the host's cores less the cores granted to the heavy leases still live.
        // A landing is bounded by its slots and their width instead, so other work's grants, most of them unused, do not shut it out.
        var heavyRoom = byCores ? slotWidth : HeavyRoom(kind, ask, snapshot?.Cpus, leases);
        if (heavyRoom < wantCores)
            return Refuse("cpu", $"{leases.Where(l => l.Class == HeavyClass).Sum(l => l.Cores)} of {snapshot?.Cpus} cores are granted to heavy leases, {wantCores} asked at least");
        var share = heavyRoom is null || byCores || ask!.Landing ? default : LeaseShare.For(ask!.Session, snapshot!.Cpus!.Value, leases.Where(l => l.Class == HeavyClass).ToList(), c.Runs.Leases.WaitingSessions());
        // A session with nothing yet starts at its minimum even when that is over the share: refused, it would wait for ever.
        if (share.Room < wantCores && share.Held > 0)
            return Refuse("share", $"this session holds {share.Held} cores, its share is {share.Share} of {snapshot?.Cpus} while {share.Waiting} other session(s) wait for cores") with { ShareCores = share.Share };
        if (host?.FreeAfterReserveMb is { } free && free - leasedMb < requestMb)
            return Refuse("memory", $"{free - leasedMb} MiB free after the reserve and {leasedMb} MiB leased, {requestMb} MiB asked", "host");
        if (cgroupRoom is { } left && left < requestMb)
            return Refuse("memory", $"the caller's cgroup has {left} MiB left of its maximum after the {settings.ReserveMb} MiB reserve, what it uses and what its leases still grow into, {requestMb} MiB asked", "cgroup");
        var granted = ask is null || room is null ? (int?)null : Math.Min(Math.Min(Math.Max(ask.Cores, wantCores), room.Value), Math.Min(heavyRoom ?? int.MaxValue, share.Room is { } fair ? Math.Max(fair, wantCores) : int.MaxValue));
        return Shown(new AdmitBody(true, "none", null, running, kind, requestMb, host, leases.Count, leasedCores, leasedMb, room, granted, CgroupRoomMb: cgroupRoom, ShareCores: share.Room is null ? null : share.Share), measure);
    }

    internal const string HeavyClass = "heavy";

    // derive: together the landing checks may pin at most half the box (each cpus / (2 * slots) cores, 4 of 24), so they cannot saturate it alone; three, so that one long check does not hold every repository.
    internal const int LandingSlots = 3;

    /// <summary>Cores a heavy lease may still be granted: the host's cores less those granted to the live heavy leases (leases inside another are part of it). Null when the ask is not a heavy lease or the host does not say its cores.</summary>
    private static int? HeavyRoom(string? kind, LeaseAsk? ask, int? cpus, IReadOnlyList<AdmitLease> leases) =>
        ask is null || kind != HeavyClass || cpus is not { } cores ? null : Math.Max(0, cores - leases.Where(l => l.Class == HeavyClass).Sum(l => l.Cores));

    internal static AdmitBody Shown(AdmitBody body, RoomReading measure) =>
        body with { RoomFrom = measure.From, FreeCores = measure.Free is { } f ? Math.Round(f, 2) : null, UnseenCores = measure.Unseen is { } u ? Math.Round(u, 2) : null, WindowSeconds = measure.Window is { } w ? Math.Round(w, 1) : null };

    /// <summary>Cores nobody uses: measured from the host's CPU time when it gives some (work with no lease shows in it), less what the leases not yet visible in that window will take; else the claims alone.</summary>
    private static async Task<RoomReading> RoomAsync(ConsoleContext c, IHostSource source, HostSnapshot? snapshot, IReadOnlyList<AdmitLease> leases, int running, int leasedCores, CancellationToken ct)
    {
        if (snapshot?.Cpus is not { } cpus)
            return new(null, "none");
        var cpu = c.Runs.Leases.Cpu;
        var first = !cpu.HasEarlier;
        var read = snapshot.Cpu is { } ticks ? cpu.Observe(ticks, cpus) : null;
        if (read is null && first && snapshot.Cpu is not null)
        {
            // derive: one look cannot say what is free; wait out the shortest window the CpuWindow reads (a fifth of a second) once, on the first ask after a start.
            await Task.Delay(SettleFirstLook, ct);
            if ((await ReadAsync(source, ct))?.Cpu is { } later)
                read = cpu.Observe(later, cpus);
        }
        // derive: with no CPU time to go by, a run this server started is one process on one core until the host's load shows it.
        if (read is null)
            return new(Math.Max(0, cpus - running - leasedCores), "leases");
        var unseen = c.Runs.Leases.UnseenCores(leases, read.WindowSeconds);
        return new((int)Math.Clamp(Math.Floor(read.FreeCores - unseen), 0, cpus), "measured", read.FreeCores, unseen, read.WindowSeconds, read.IdleCores);
    }

    /// <summary>The room for a landing's check: idle cores only, since the pool's runs and other checks run niced and hold their core, less the whole width of every lease just granted. Its processes may not
    /// run yet and the pressure average has not moved, so asks made back to back would otherwise all be told the same cores.</summary>
    private static RoomReading IdleRoom(ConsoleContext c, int cpus, IReadOnlyList<AdmitLease> leases, RoomReading measure)
    {
        var now = c.Runs.Leases.Now;
        var granted = leases.Where(l => now - l.Acquired < AdmitLeases.LoadWindow).Sum(l => l.Cores);
        var room = measure.Idle is { } idle ? (int)Math.Clamp(Math.Floor(idle - granted), 0, cpus) : 0;
        return measure with { Cores = room, Free = measure.Idle, Unseen = granted };
    }

    // derive: the shortest window CpuWindow reads is a fifth of a second of CPU time; the first look waits that out plus slack.
    private static readonly TimeSpan SettleFirstLook = TimeSpan.FromMilliseconds(250);

    private static async Task<HostSnapshot?> ReadAsync(IHostSource source, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ConsoleSystem.Probe);
        try
        {
            return await source.ReadAsync(limit.Token);
        }
        catch (Exception e) when (e is ChargehandException or OperationCanceledException or HttpRequestException or IOException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
