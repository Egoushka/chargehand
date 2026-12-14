using Chargehand.Kernel;
using Chargehand.Modules.Runners.Api;

namespace Chargehand.Server;

/// <summary>What <c>GET /v1/admit</c> answers, in the shape of the homelab capacity governor so a caller that asked that one points at chargehand unchanged. <paramref name="Limit"/>: <c>none</c>, <c>cpu</c>, <c>memory</c>, <c>capacity</c> or <c>halt</c>.</summary>
public sealed record AdmitBody(bool Admit, string Limit, string? Detail, int Running, string? Class, int RequestMb, HostBody? Host);

/// <summary>One answer to "may one more agent start on this box now?" from the live probes chargehand already uses to admit its own runs (ADR 0099, 0103), so a second implementation of admission is not needed. It peeks: nothing is counted as started.</summary>
internal static class ConsoleAdmit
{
    private static readonly TimeSpan Probe = TimeSpan.FromSeconds(3);

    public static async Task<AdmitBody> BuildAsync(ConsoleContext c, string? kind, long? requestBytes, CancellationToken ct)
    {
        var settings = c.Profile?.Driven?.Admission ?? new DrivenAdmission();
        var requestMb = requestBytes is > 0 ? (int)Math.Min(int.MaxValue, (requestBytes.Value + 1_048_575) / 1_048_576) : settings.DefaultRequestMb;
        var snapshot = await ReadAsync(c.Driven?.Host ?? new HostProbe(), ct);
        var host = snapshot is null ? null : new HostBody(snapshot.AvailableMb, snapshot.TotalMb, snapshot.SwapTotalMb, snapshot.SwapFreeMb, snapshot.Load1, snapshot.Cpus, snapshot.AvailableMb - settings.ReserveMb, settings.ReserveMb, settings.MaxLoadPerCpu);
        var running = c.Runs.Running;
        if (c.Runs.Halted)
            return new AdmitBody(false, "halt", RunService.HaltedMessage, running, kind, requestMb, host);
        var load = await c.Runs.PeekAsync(ct);
        if (!load.Admit)
            return new AdmitBody(false, load.Detail?.StartsWith("load", StringComparison.Ordinal) == true ? "cpu" : "capacity", load.Detail, running, kind, requestMb, host);
        using var admission = new HostAdmission(new HostProbe(), settings);
        var fit = admission.Assess(snapshot, requestMb);
        if (!fit.Fits)
            return new AdmitBody(false, fit.Detail?.Contains("memory", StringComparison.Ordinal) == true ? "memory" : "cpu", fit.Detail, running, kind, requestMb, host);
        return new AdmitBody(true, "none", null, running, kind, requestMb, host);
    }

    private static async Task<HostSnapshot?> ReadAsync(IHostSource source, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Probe);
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
