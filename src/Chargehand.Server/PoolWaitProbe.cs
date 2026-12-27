using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Chargehand.Modules.Forge.Api;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

internal sealed record PoolWaitProbeOptions(
    string DeployState = "/var/lib/homelab-sync",
    string DeployRepository = "/srv/homelab",
    string Proc = "/proc");

/// <summary>Looks at pool waits in process (ADR 0106): the wheelhouse grammar and the reads behind each kind, with no <c>gh</c> or <c>ws</c> on PATH.
/// A read that fails, or a look that outlives the governor's period, leaves the wait open; only a condition the grammar parses is ever looked at.</summary>
internal sealed partial class PoolWaitProbe : IWaitProbe, IDisposable
{
    private readonly Func<RemoteRepository, IIntegrationHost?> _hosts;
    private readonly IRunLog _log;
    private readonly TimeSpan _look;
    private readonly PoolWaitProbeOptions _options;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, bool> _producers = new(StringComparer.Ordinal);

    public PoolWaitProbe(Func<RemoteRepository, IIntegrationHost?> hosts, IRunLog log, TimeSpan look,
        PoolWaitProbeOptions? options = null, HttpMessageHandler? handler = null)
    {
        _hosts = hosts;
        _log = log;
        _look = look;
        _options = options ?? new PoolWaitProbeOptions();
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public void Dispose() => _http.Dispose();

    public string? Problem(WaitCondition condition) => WaitGrammar.Parse(condition) is null ? WaitGrammar.Invalid : null;

    public async Task<string?> OutcomeAsync(PoolWait wait, CancellationToken ct)
    {
        if (WaitGrammar.Parse(wait.Condition) is not { } spec)
            throw new ArgumentException(WaitGrammar.Invalid, nameof(wait));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_look);
        try
        {
            return spec.Kind switch
            {
                WaitKind.Pr or WaitKind.Train => await PrOutcomeAsync(wait, spec, limit.Token).ConfigureAwait(false),
                WaitKind.Run => await RunOutcomeAsync(wait, spec, limit.Token).ConfigureAwait(false),
                WaitKind.Deploy => await DeployOutcomeAsync(spec, limit.Token).ConfigureAwait(false),
                WaitKind.Child or WaitKind.Session => await ChildOutcomeAsync(spec, limit.Token).ConfigureAwait(false),
                WaitKind.Http => await HttpOutcomeAsync(spec, limit.Token).ConfigureAwait(false),
                WaitKind.File => FileOutcome(wait, spec),
                _ => null,
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<string?> PrOutcomeAsync(PoolWait wait, WaitSpec spec, CancellationToken ct)
    {
        var repo = ParseRepository(spec.Repo ?? wait.Item.Repository);
        if (repo is null || _hosts(repo) is not { } host)
            return null;
        var snapshot = await host.GetAsync(repo, spec.Number, ct).ConfigureAwait(false);
        return PrOutcome(snapshot, spec.Kind == WaitKind.Train ? PrWant.Merged : spec.Want);
    }

    internal static string? PrOutcome(PrSnapshot p, PrWant want)
    {
        var state = p.Merged ? "merged" : p.Closed ? "closed" : "open";
        var checks = ChecksOf(p.Checks);
        return want switch
        {
            PrWant.Merged => state == "merged" ? "merged" : state == "closed" ? "closed without a merge" : null,
            PrWant.Green => state == "merged" || (state == "open" && checks == "pass") ? (state == "merged" ? "merged" : "checks passed")
                : state == "closed" ? "closed without a merge" : checks == "fail" ? "checks failed" : null,
            PrWant.Red => checks == "fail" && state == "open" ? "checks failed" : state != "open" ? (state == "merged" ? "merged" : "closed without a merge") : null,
            _ => null,
        };
    }

    internal static string ChecksOf(IReadOnlyList<CheckStatus> checks) =>
        checks.Count == 0 ? "none"
        : checks.Any(c => c.Outcome is CheckOutcome.Failed or CheckOutcome.Other) ? "fail"
        : checks.Any(c => c.Outcome == CheckOutcome.Pending) ? "pending"
        : "pass";

    private async Task<string?> RunOutcomeAsync(PoolWait wait, WaitSpec spec, CancellationToken ct)
    {
        var repo = ParseRepository(spec.Repo ?? wait.Item.Repository);
        if (repo is null || spec.Id is not { Length: > 0 } id || _hosts(repo) is not { } host)
            return null;
        var fact = await host.WorkflowRunAsync(repo, id, ct).ConfigureAwait(false);
        return RunOutcome(fact);
    }

    internal static string? RunOutcome(WorkflowRunFact fact) =>
        fact.Status != "completed" ? null
        : "completed, " + (fact.Conclusion is { Length: > 0 } conclusion ? conclusion : "no conclusion");

    private async Task<string?> DeployOutcomeAsync(WaitSpec spec, CancellationToken ct)
    {
        if (spec.Id is not { Length: > 0 } id)
            return null;
        string? deployed;
        HashSet<string> skipped;
        try
        {
            var deployedPath = Path.Combine(_options.DeployState, "deployed");
            deployed = File.Exists(deployedPath)
                ? File.ReadAllLines(deployedPath).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0)
                : null;
            var skippedPath = Path.Combine(_options.DeployState, "skipped");
            skipped = File.Exists(skippedPath)
                ? File.ReadAllLines(skippedPath).Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        if (deployed is null)
            return null;
        string resolved;
        int exit;
        try
        {
            var rev = await GitAsync(["rev-parse", "-q", "--verify", $"{id}^{{commit}}"], ct).ConfigureAwait(false);
            if (rev.ExitCode != 0 || rev.Output.Trim() is not { Length: > 0 } full)
                return null;
            resolved = full;
            var ancestor = await GitAsync(["merge-base", "--is-ancestor", resolved, deployed], ct).ConfigureAwait(false);
            exit = ancestor.ExitCode;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
        if (exit == 0)
            return "deployed";
        if (exit != 1)
            return null;
        return skipped.Contains(resolved) ? "skipped" : null;
    }

    private async Task<string?> ChildOutcomeAsync(WaitSpec spec, CancellationToken ct)
    {
        if (spec.Id is not { Length: > 0 } id)
            return null;
        var entry = await _log.ReadAsync(id, ct).ConfigureAwait(false);
        return entry.Run is not null ? "done" : null;
    }

    private async Task<string?> HttpOutcomeAsync(WaitSpec spec, CancellationToken ct)
    {
        if (spec.Url is not { Length: > 0 } url || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            return (int)response.StatusCode == spec.Status ? "status " + spec.Status.ToString(CultureInfo.InvariantCulture) : null;
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            return null;
        }
    }

    private string? FileOutcome(PoolWait wait, WaitSpec spec)
    {
        if (spec.Path is not { Length: > 0 } path)
            return null;
        var key = $"{wait.Item.Key}|{wait.Condition.Kind}:{wait.Condition.Key}";
        if (File.Exists(path) || Directory.Exists(path))
        {
            _producers.TryRemove(key, out _);
            return "exists";
        }
        if (spec.By is { } by)
        {
            var alive = Directory.Exists(Path.Combine(_options.Proc, by.ToString(CultureInfo.InvariantCulture)));
            return alive ? null : "producer exited";
        }
        var (ok, alivePath) = ScanProducers(path);
        if (alivePath)
        {
            _producers[key] = true;
            return null;
        }
        if (ok && _producers.TryRemove(key, out _))
            return "producer exited";
        return null;
    }

    /// <summary>Scans numeric entries of <see cref="PoolWaitProbeOptions.Proc"/> for a command line naming <paramref name="path"/> (own pid and <c>wait-on</c> commands excluded).</summary>
    private (bool Ok, bool Alive) ScanProducers(string path)
    {
        string[] dirs;
        try
        {
            dirs = Directory.GetDirectories(_options.Proc);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return (false, false);
        }
        var own = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        foreach (var dir in dirs)
        {
            var name = Path.GetFileName(dir);
            if (name.Length == 0 || !name.All(char.IsAsciiDigit) || name == own)
                continue;
            string line;
            try
            {
                line = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir, "cmdline"))).Replace('\0', ' ');
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            if (line.Contains(path, StringComparison.Ordinal) && !WaitOn().IsMatch(line))
                return (true, true);
        }
        return (true, false);
    }

    private async Task<(int ExitCode, string Output)> GitAsync(string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(_options.DeployRepository);
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("git did not start");
        try
        {
            var error = process.StandardError.ReadToEndAsync(ct);
            var output = await process.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            await error.ConfigureAwait(false);
            return (process.ExitCode, output);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
    }

    private static RemoteRepository? ParseRepository(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var slash = text.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0 || slash == text.Length - 1 || text.IndexOf('/', slash + 1) >= 0)
            return null;
        return new RemoteRepository(text[..slash], text[(slash + 1)..]);
    }

    [GeneratedRegex(@"\bwait-on\b", RegexOptions.CultureInvariant)]
    private static partial Regex WaitOn();
}
