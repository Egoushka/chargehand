using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>What GitHub says about the issues of one repository, in one GraphQL call per repository: whether each is open, and a pull request that closes it and is open or merged
/// (closed-unmerged pull requests are not asked for). Answers are kept for <paramref name="keep"/> (the governor's own period). Any failure reads as "not known".</summary>
internal sealed class GhIssueFacts(string gh, TimeSpan keep, TimeProvider time) : IIssueFacts
{
    private readonly Dictionary<(string Repository, int Issue), (DateTimeOffset At, IssueFact Fact)> _seen = [];

    public async Task<IReadOnlyDictionary<int, IssueFact>?> ReadAsync(string repository, IReadOnlyCollection<int> issues, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var facts = new Dictionary<int, IssueFact>();
        var missing = new List<int>();
        foreach (var issue in issues)
        {
            if (_seen.TryGetValue((repository, issue), out var hit) && now - hit.At < keep)
                facts[issue] = hit.Fact;
            else
                missing.Add(issue);
        }
        if (missing.Count == 0)
            return facts;
        var slash = repository.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0)
            return null;
        try
        {
            var json = await RunAsync(["api", "graphql", "-f", "query=" + Query(missing), "-f", "owner=" + repository[..slash], "-f", "name=" + repository[(slash + 1)..]], ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("repository", out var repo) || repo.ValueKind != JsonValueKind.Object)
                return null;
            foreach (var issue in missing)
            {
                if (!repo.TryGetProperty("i" + issue.ToString(CultureInfo.InvariantCulture), out var node) || node.ValueKind != JsonValueKind.Object)
                    continue;
                var fact = Fact(node);
                _seen[(repository, issue)] = (now, fact);
                facts[issue] = fact;
            }
            return facts;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or JsonException or KeyNotFoundException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    internal static string Query(IEnumerable<int> issues)
    {
        var query = new StringBuilder("query($owner: String!, $name: String!) { repository(owner: $owner, name: $name) {");
        foreach (var issue in issues)
        {
            var n = issue.ToString(CultureInfo.InvariantCulture);
            query.Append(" i").Append(n).Append(": issue(number: ").Append(n).Append(") { state closedByPullRequestsReferences(first: 20) { nodes { number state } } }");
        }
        return query.Append(" } }").ToString();
    }

    internal static IssueFact Fact(JsonElement issue)
    {
        var open = issue.GetProperty("state").GetString() == "OPEN";
        int? pull = null;
        if (issue.TryGetProperty("closedByPullRequestsReferences", out var refs) && refs.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array)
            foreach (var node in nodes.EnumerateArray())
                if (node.TryGetProperty("state", out var state) && (state.GetString() is "OPEN" or "MERGED") && node.TryGetProperty("number", out var number))
                {
                    pull = number.GetInt32();
                    break;
                }
        return new IssueFact(open, pull);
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
