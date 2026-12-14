using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>Looks at pool waits through <c>gh</c> (ADR 0106): a pull request to merge (<c>merge</c>) and a CI run to finish (<c>run</c>). The key is <c>owner/repo#number</c>.
/// A look ends by <paramref name="look"/>, the governor's own period: a look that outlasts the next tick has no use.</summary>
internal sealed partial class PoolWaitProbe(string gh, TimeSpan look) : IWaitProbe
{
    [GeneratedRegex(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+#[0-9]+\z")]
    private static partial Regex KeyShape();

    public string? Problem(WaitCondition condition) =>
        condition.Kind is not ("merge" or "run") ? "no probe watches this kind of wait; the worker goes on itself"
        : KeyShape().IsMatch(condition.Key) ? null : "a wait key is owner/repo#number";

    public async Task<string?> OutcomeAsync(WaitCondition condition, CancellationToken ct)
    {
        if (Problem(condition) is { } problem)
            throw new ArgumentException(problem);
        var hash = condition.Key.IndexOf('#', StringComparison.Ordinal);
        var repo = condition.Key[..hash];
        var number = condition.Key[(hash + 1)..];
        var json = condition.Kind == "merge"
            ? await RunAsync(["pr", "view", number, "-R", repo, "--json", "state"], ct).ConfigureAwait(false)
            : await RunAsync(["run", "view", number, "-R", repo, "--json", "status,conclusion"], ct).ConfigureAwait(false);
        return condition.Kind == "merge" ? MergeOutcome(json) : RunOutcome(json);
    }

    /// <summary>Open is no result; merged and closed are.</summary>
    internal static string? MergeOutcome(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("state").GetString() switch
        {
            "MERGED" => "merged",
            "CLOSED" => "closed without a merge",
            _ => null,
        };
    }

    /// <summary>A run that has not completed is no result; the conclusion is.</summary>
    internal static string? RunOutcome(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.GetProperty("status").GetString() != "completed")
            return null;
        return "completed, " + (doc.RootElement.GetProperty("conclusion").GetString() is { Length: > 0 } conclusion ? conclusion : "no conclusion");
    }

    private async Task<string> RunAsync(string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(gh) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(look);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("gh did not start");
        try
        {
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            var output = await process.StandardOutput.ReadToEndAsync(limit.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            await error.ConfigureAwait(false);
            return process.ExitCode == 0 ? output : throw new InvalidOperationException("gh exited " + process.ExitCode);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
    }
}
