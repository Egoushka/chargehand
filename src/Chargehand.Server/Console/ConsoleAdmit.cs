using Chargehand.Kernel;
using Chargehand.Modules.Runners.Api;

namespace Chargehand.Server;

/// <summary>What <c>GET /v1/admit</c> answers, in the shape of the homelab capacity governor so a caller that asked that one points at chargehand unchanged. <paramref name="Limit"/>: <c>none</c>, <c>cpu</c>, <c>memory</c>, <c>capacity</c> or <c>halt</c>.</summary>
/// <param name="Leases">Claims held on the box by callers that took a lease (<c>POST /v1/admit/leases</c>); each counts against the room until released or expired.</param>
/// <param name="RoomCores">Cores nobody holds: the host's cores less the runs this server has started and the cores leased; null when the host does not say how many it has.</param>
/// <param name="GrantedCores">On a lease: the width the caller is pinned to.</param>
public sealed record AdmitBody(bool Admit, string Limit, string? Detail, int Running, string? Class, int RequestMb, HostBody? Host, int Leases = 0, int LeasedCores = 0, int LeasedMb = 0, int? RoomCores = null,
    int? GrantedCores = null, string? LeaseId = null, DateTimeOffset? ExpiresAt = null);

/// <summary>What a caller wants from a lease: a width in cores (at least <paramref name="MinCores"/> or it is refused) and, when it knows, its memory request in MiB.</summary>
internal sealed record LeaseAsk(int Cores, int MinCores, int? RequestMb);

/// <summary>One answer to "may one more agent start on this box now?" from the live probes chargehand already uses to admit its own runs (ADR 0099, 0103), so a second implementation of admission is not needed. It peeks: nothing is counted as started.</summary>
internal static class ConsoleAdmit
{
    public static async Task<AdmitBody> BuildAsync(ConsoleContext c, string? kind, long? requestBytes, CancellationToken ct, LeaseAsk? ask = null)
    {
        var settings = c.Profile?.Driven?.Admission ?? new DrivenAdmission();
        var requestMb = requestBytes is > 0 ? (int)Math.Min(int.MaxValue, (requestBytes.Value + 1_048_575) / 1_048_576)
            : ask?.RequestMb ?? (kind is null ? null : c.Runs.Leases.MeasuredMb(kind)) ?? settings.DefaultRequestMb;
        var snapshot = await ReadAsync(c.Driven?.Host ?? new HostProbe(), ct);
        var host = snapshot is null ? null : new HostBody(snapshot.AvailableMb, snapshot.TotalMb, snapshot.SwapTotalMb, snapshot.SwapFreeMb, snapshot.Load1, snapshot.Cpus, snapshot.AvailableMb - settings.ReserveMb, settings.ReserveMb, settings.MaxLoadPerCpu);
        var running = c.Runs.Running;
        var leases = c.Runs.Leases.Live();
        var (leasedCores, leasedMb) = (leases.Sum(l => l.Cores), leases.Sum(l => l.PendingMb));
        // derive: a run this server started is one process on one core until the host's load shows it.
        var room = snapshot?.Cpus is { } cpus ? Math.Max(0, cpus - running - leasedCores) : (int?)null;
        AdmitBody Refuse(string limit, string? detail) => new(false, limit, detail, running, kind, requestMb, host, leases.Count, leasedCores, leasedMb, room);
        if (c.Runs.Halted)
            return Refuse("halt", RunService.HaltedMessage);
        var load = await c.Runs.PeekAsync(ct);
        if (!load.Admit)
            return Refuse(load.Detail?.StartsWith("load", StringComparison.Ordinal) == true ? "cpu" : "capacity", load.Detail);
        using var admission = new HostAdmission(new HostProbe(), settings);
        var fit = admission.Assess(snapshot, requestMb);
        if (!fit.Fits)
            return Refuse(fit.Detail?.Contains("memory", StringComparison.Ordinal) == true ? "memory" : "cpu", fit.Detail);
        var wantCores = Math.Max(1, ask?.MinCores ?? 1);
        if (room is null && leases.Count > 0)
            return Refuse("cpu", "no host reading: one lease at a time");
        if (room < wantCores)
            return Refuse("cpu", $"{room} cores free of {snapshot?.Cpus}: {leasedCores} leased, {running} runs started");
        if (host?.FreeAfterReserveMb is { } free && free - leasedMb < requestMb)
            return Refuse("memory", $"{free - leasedMb} MiB free after the reserve and {leasedMb} MiB leased, {requestMb} MiB asked");
        var granted = ask is null || room is null ? (int?)null : Math.Min(Math.Max(ask.Cores, wantCores), room.Value);
        return new AdmitBody(true, "none", null, running, kind, requestMb, host, leases.Count, leasedCores, leasedMb, room, granted);
    }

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
