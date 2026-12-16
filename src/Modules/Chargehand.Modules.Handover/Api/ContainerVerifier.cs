using System.Diagnostics;
using System.Text.Json;
using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;

namespace Chargehand.Modules.Handover.Api;

/// <param name="Image">The session image (it has the toolchains and git).</param>
/// <param name="SourcePath">chargehand's checkout of the pinned commit, mounted read-only into the workspace helper.</param>
/// <param name="ProxyUrl">The batch's egress proxy, so a restore can reach the allowlisted registries; the container has no other route out.</param>
/// <param name="Shared">The batch's cache volumes and test services (ADR 0048): the verification restores from the same caches and reaches the same services as the session did; null: neither.</param>
public sealed record ContainerVerifierSettings(string Image, string SourcePath, string BaseCommit, string Network, string ProxyUrl, int MemoryMb, double Cpus, int Pids, SharedServicesPlan? Shared = null);

/// <summary>Runs the repository's tests on a session's branch in a fresh container (ADR 0039). The session's own container and workspace are removed first; a new workspace is
/// cloned at the base commit; only the bundle (in the session's output volume) is carried over, and the branch is checked out from it. The container gets the batch network's proxy
/// and nothing else in its environment: no model credential and no run token. Its one stdout record is read after it ends, so nothing the tests print can be mistaken for a verdict.</summary>
public sealed class ContainerVerifier(IContainerEngine engine, IWorkspaceEngine workspace, ContainerVerifierSettings settings, TimeSpan? poll = null, TimeSpan? slack = null, IOutVolumeEngine? files = null) : IBranchVerifier
{
    /// <summary>What starts the one record line <c>chargehand verify-branch</c> prints in the container.</summary>
    public const string Marker = "CHARGEHAND_VERIFICATION ";

    private const int LogBytes = 64 * 1024;
    private static readonly TimeSpan DefaultPoll = TimeSpan.FromSeconds(1);

    /// <summary>How long past the verification's own timeout the container may run before it is killed as stuck: a tenth of the timeout itself (so a longer allowance also gets a longer
    /// grace for the checkout and typecheck chargehand's wrapper does before the command), never under 30 seconds.</summary>
    private static TimeSpan DefaultSlack(TimeSpan timeout) => TimeSpan.FromSeconds(Math.Max(30, timeout.TotalSeconds * 0.1));

    public async Task<VerificationRecord> VerifyAsync(BranchVerification verification, CancellationToken ct)
    {
        var run = verification.RunId;
        var pollEvery = poll ?? DefaultPoll;
        await engine.RemoveAsync($"chargehand-{run}", ct);
        await engine.RemoveVolumeAsync(RunnerNames.Work(run), ct);
        await workspace.PrepareWorkspaceAsync(new WorkspaceSpec(run, settings.Image, settings.SourcePath, RunnerNames.Work(run), verification.Branch, settings.BaseCommit), ct);
        Dictionary<string, string> env = new(settings.Shared?.Environment() ?? new Dictionary<string, string>(), StringComparer.Ordinal) { ["HTTPS_PROXY"] = settings.ProxyUrl, ["HTTP_PROXY"] = settings.ProxyUrl };
        settings.Shared?.BypassProxy(env);
        var blind = await WriteBlindBundlesAsync(verification, ct);
        var spec = new ContainerSpec(run, settings.Image, RunnerNames.Work(run), RunnerNames.Out(run), settings.Network, env,
            settings.MemoryMb, settings.Cpus, settings.Pids,
            ["verify-branch", "--bundle", "/out/chargehand.bundle", "--branch", verification.Branch, "--timeout-seconds", ((int)Math.Ceiling(verification.Timeout.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture), .. blind, "--", .. verification.Argv],
            Caches: settings.Shared?.Caches is { Count: > 0 } caches ? caches : null, Home: settings.Shared?.Home);
        var id = await engine.StartAsync(spec, ct);
        var started = Stopwatch.StartNew();
        try
        {
            var deadline = verification.Timeout + (slack ?? DefaultSlack(verification.Timeout));
            ContainerState state;
            while (true)
            {
                state = await engine.InspectAsync(id, ct);
                if (state.Status != ContainerStatus.Running)
                    break;
                if (started.Elapsed > deadline)
                {
                    await engine.SignalAsync(id, "SIGKILL", CancellationToken.None);
                    return new VerificationRecord(verification.Argv, "detected", -1, "the verification container did not finish in time and was killed", true, started.Elapsed, true);
                }
                await Task.Delay(pollEvery, ct);
            }
            var logs = await engine.LogsTailAsync(id, LogBytes, ct);
            return Parse(logs, verification, state, started.Elapsed);
        }
        finally
        {
            await engine.RemoveAsync(id, CancellationToken.None);
        }
    }

    /// <summary>Puts each tests bundle in the session output volume and returns the <c>--tests-bundle</c> arguments that name them.</summary>
    private async Task<List<string>> WriteBlindBundlesAsync(BranchVerification v, CancellationToken ct)
    {
        List<string> args = [];
        if (v.ExtraBundles is not { Count: > 0 } bundles)
            return args;
        if (files is null || bundles.Count > ContainerTemplate.MaxBlindBundles)
            throw new InvalidOperationException("the blind tests bundles cannot be carried into the verification container");
        if (bundles.Any(b => new FileInfo(b.Path).Length > ContainerTemplate.MaxBlindBundleBytes))
            throw new InvalidOperationException("a blind tests bundle is larger than the verification container accepts");
        for (var i = 0; i < bundles.Count; i++)
        {
            var name = ContainerTemplate.BlindBundleFile(i);
            await files.WriteOutFileAsync(new OutFileSpec(v.RunId, settings.Image, RunnerNames.Out(v.RunId), name), await File.ReadAllBytesAsync(bundles[i].Path, ct), ct);
            args.AddRange(["--tests-bundle", $"/out/{name}@{bundles[i].Branch}"]);
        }
        return args;
    }

    private static BlindTestResult? BlindOf(JsonElement r)
    {
        if (!r.TryGetProperty("blind", out var b) || b.ValueKind != JsonValueKind.Object)
            return null;
        return new BlindTestResult(b.GetProperty("count").GetInt32(), b.GetProperty("failed").GetInt32(), Strings(b, "names"), Strings(b, "uncompilable"));
    }

    private static List<string> Strings(JsonElement o, string key) =>
        o.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array ? [.. a.EnumerateArray().Select(x => x.GetString() ?? "")] : [];

    /// <summary>The last <see cref="Marker"/> line of the logs; a container that ended without one failed, with its logs (and a note if it ran out of memory) as the reason.</summary>
    private static VerificationRecord Parse(string logs, BranchVerification v, ContainerState state, TimeSpan elapsed)
    {
        var line = logs.Split('\n').LastOrDefault(l => l.StartsWith(Marker, StringComparison.Ordinal));
        if (line is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(line[Marker.Length..]);
                var r = doc.RootElement;
                return new VerificationRecord([.. r.GetProperty("argv").EnumerateArray().Select(a => a.GetString()!)], "detected", r.GetProperty("exit_code").GetInt32(),
                    r.GetProperty("output_tail").GetString() ?? "", r.GetProperty("timed_out").GetBoolean(), TimeSpan.FromMilliseconds(r.GetProperty("duration_ms").GetInt64()), true, BlindOf(r));
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                // Falls through to the failure below.
            }
        }
        var note = state.OomKilled ? "the verification container ran out of memory. " : "the verification container ended without a record. ";
        var tail = logs.Length > 4000 ? logs[^4000..] : logs;
        return new VerificationRecord(v.Argv, "detected", state.ExitCode is { } code and not 0 ? code : -1, note + tail, false, elapsed, true);
    }
}
