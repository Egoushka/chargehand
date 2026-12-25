using Chargehand.Kernel;

namespace Chargehand.Modules.Landing.Api;

/// <summary><c>Raced</c>: the saved copy moved. <c>Unreachable</c>: the network or GitHub did not answer; retry later. <c>Refused</c>: a rule on
/// GitHub (a required status, a ruleset, a protected branch) said no. <c>Failed</c>: anything else git reported.</summary>
public enum PushState { Pushed, Raced, Unreachable, Refused, Failed }

/// <param name="Message">Git's own words for a push that did not go through; never a credential.</param>
public sealed record PushResult(PushState State, string Message);

/// <summary>Where the landed commits are saved (ADR 0102, D-274): GitHub, behind the service. The mirror takes a commit before the service's own main
/// does (ADR 0102): a landing GitHub does not accept is held, and main stays where it was.</summary>
public interface ILandingMirror
{
    /// <summary>Fetches the saved copy of <paramref name="branch"/> into the store and returns its commit, or null when there is no remote or no such branch.</summary>
    Task<string?> FetchAsync(string repoDir, string branch, CancellationToken ct);

    /// <summary>Fast-forwards the saved copy to <paramref name="commit"/>. Never forces: a moved remote is <see cref="PushState.Raced"/>.</summary>
    Task<PushResult> PushAsync(string repoDir, string commit, string branch, CancellationToken ct);

    /// <summary>Removes a side branch of the saved copy. A branch that stays behind is untidy, not wrong, so a failure is not reported.</summary>
    Task DeleteAsync(string repoDir, string branch, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>The mirror over plain git and one named remote. The credential is whatever git's own helper or <paramref name="environment"/> gives; this class never reads or prints one.</summary>
public sealed class GitMirror(string remote = "origin", IReadOnlyDictionary<string, string>? environment = null, TimeSpan? limit = null) : ILandingMirror
{
    /// <summary>How long one call to the remote may take. A push holds the repository's turn and no cancel reaches it, so a connection that
    /// GitHub accepts and then leaves silent would stop every landing in that repository, forced ones too. A push of one commit takes seconds.</summary>
    private readonly TimeSpan _limit = limit ?? TimeSpan.FromMinutes(5);

    public async Task DeleteAsync(string repoDir, string branch, CancellationToken ct)
    {
        await GitRunner.RunAsync(repoDir, ["push", "-q", remote, "--delete", $"refs/heads/{branch}"], ct, _limit, environment: environment);
        await GitRunner.RunAsync(repoDir, ["update-ref", "-d", $"refs/remotes/{remote}/{branch}"], ct);
    }

    public async Task<string?> FetchAsync(string repoDir, string branch, CancellationToken ct)
    {
        var tracking = $"refs/remotes/{remote}/{branch}";
        var f = await GitRunner.RunAsync(repoDir, ["fetch", "-q", remote, $"+refs/heads/{branch}:{tracking}"], ct, _limit, environment: environment);
        if (f.ExitCode != 0)
            return null;
        var r = await GitRunner.RunAsync(repoDir, ["rev-parse", "--verify", tracking], ct);
        return r.ExitCode == 0 ? r.Stdout.Trim() : null;
    }

    public async Task<PushResult> PushAsync(string repoDir, string commit, string branch, CancellationToken ct)
    {
        var r = await GitRunner.RunAsync(repoDir, ["push", "-q", remote, $"{commit}:refs/heads/{branch}"], ct, _limit, environment: environment);
        if (r.ExitCode == 0)
        {
            await GitRunner.RunAsync(repoDir, ["update-ref", $"refs/remotes/{remote}/{branch}", commit], ct);
            return new PushResult(PushState.Pushed, "");
        }
        return new PushResult(r.TimedOut ? PushState.Unreachable : Classify(r.Stderr), r.Stderr.Trim());
    }

    /// <summary>Git's refusal words -> the state. A rule is never retried and never worked around; a network word is retried by the run.</summary>
    public static PushState Classify(string stderr)
    {
        if (Any(stderr, "non-fast-forward", "fetch first", "stale info"))
            return PushState.Raced;
        if (Any(stderr, "GH013", "required status check", "Repository rule violations", "push declined due to repository rule", "protected branch", "Changes must be made through a pull request"))
            return PushState.Refused;
        if (Any(stderr, "Could not resolve host", "Failed to connect", "Connection timed out", "Connection refused", "Connection reset", "Operation timed out",
                "early EOF", "hung up unexpectedly", "RPC failed", "returned error: 5"))
            return PushState.Unreachable;
        return PushState.Failed;
    }

    private static bool Any(string text, params string[] words) => words.Any(w => text.Contains(w, StringComparison.Ordinal));
}
