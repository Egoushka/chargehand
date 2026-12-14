using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>The wake advice from the workspace tool (ADR 0106): <c>ws idlecache plan SESSION</c> prices resuming the session (its own transcript, live prices) against a fresh one. This class holds no threshold.</summary>
internal sealed partial class WsWakePlanner(string ws, TimeSpan look) : IWakePlanner
{
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_-]*\z")]
    private static partial Regex Id();

    public async Task<WakeAdvice?> AdviseAsync(string worker, CancellationToken ct)
    {
        if (!Id().IsMatch(worker))
            return null;
        var psi = new ProcessStartInfo(ws) { RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("idlecache");
        psi.ArgumentList.Add("plan");
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(worker);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(look);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("ws did not start");
        try
        {
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            var output = await process.StandardOutput.ReadToEndAsync(limit.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            await error.ConfigureAwait(false);
            return process.ExitCode == 0 ? Parse(output) : null;
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
    }

    /// <summary>The tool's JSON: <c>action</c> is <c>resume</c> or <c>fresh</c>, <c>why</c> says what it priced. Anything else is no advice.</summary>
    internal static WakeAdvice? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("action", out var action) || action.GetString() is not ("resume" or "fresh"))
            return null;
        var why = doc.RootElement.TryGetProperty("why", out var w) ? w.GetString() ?? "" : "";
        return new WakeAdvice(action.GetString() == "resume", why);
    }
}
