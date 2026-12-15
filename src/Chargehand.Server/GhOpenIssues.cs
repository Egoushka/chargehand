using System.Diagnostics;
using System.Text.Json;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>The open issues of a repository from <c>gh issue list</c>, one call per repository and then kept for <paramref name="keep"/> (the governor's own period), so a queue of
/// many scopes in one repository is one GitHub call per tick and not one per scope. Any failure reads as "not known".</summary>
internal sealed class GhOpenIssues(string gh, TimeSpan keep, TimeProvider time) : IOpenIssues
{
    private readonly Dictionary<string, (DateTimeOffset At, IReadOnlySet<int> Open)> _seen = [];

    public async Task<IReadOnlySet<int>?> OpenAsync(string repository, CancellationToken ct)
    {
        if (_seen.TryGetValue(repository, out var hit) && time.GetUtcNow() - hit.At < keep)
            return hit.Open;
        try
        {
            var json = await RunAsync(["issue", "list", "-R", repository, "--state", "open", "--json", "number", "--limit", "100000"], ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            IReadOnlySet<int> open = doc.RootElement.EnumerateArray().Select(e => e.GetProperty("number").GetInt32()).ToHashSet();
            _seen[repository] = (time.GetUtcNow(), open);
            return open;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or JsonException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    private async Task<string> RunAsync(string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(gh) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(keep);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("gh did not start");
        try
        {
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            var output = await process.StandardOutput.ReadToEndAsync(limit.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            await error.ConfigureAwait(false);
            return process.ExitCode == 0 ? output : throw new InvalidOperationException("gh exited " + process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
    }
}
