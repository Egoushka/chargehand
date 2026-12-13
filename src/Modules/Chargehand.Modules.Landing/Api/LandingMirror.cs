using Chargehand.Kernel;

namespace Chargehand.Modules.Landing.Api;

public enum PushState { Pushed, Raced, Failed }

/// <param name="Message">Git's own words for a push that did not go through; never a credential.</param>
public sealed record PushResult(PushState State, string Message);

/// <summary>Where the landed commits are saved (ADR 0102, D-274): GitHub, behind the service. The service's own main is the truth; the mirror only
/// receives it and tells the service when someone else moved the saved copy.</summary>
public interface ILandingMirror
{
    /// <summary>Fetches the saved copy of <paramref name="branch"/> into the store and returns its commit, or null when there is no remote or no such branch.</summary>
    Task<string?> FetchAsync(string repoDir, string branch, CancellationToken ct);

    /// <summary>Fast-forwards the saved copy to <paramref name="commit"/>. Never forces: a moved remote is <see cref="PushState.Raced"/>.</summary>
    Task<PushResult> PushAsync(string repoDir, string commit, string branch, CancellationToken ct);
}

/// <summary>The mirror over plain git and one named remote. The credential is whatever git's own helper or <paramref name="environment"/> gives; this class never reads or prints one.</summary>
public sealed class GitMirror(string remote = "origin", IReadOnlyDictionary<string, string>? environment = null) : ILandingMirror
{
    public async Task<string?> FetchAsync(string repoDir, string branch, CancellationToken ct)
    {
        var tracking = $"refs/remotes/{remote}/{branch}";
        var f = await GitRunner.RunAsync(repoDir, ["fetch", "-q", remote, $"+refs/heads/{branch}:{tracking}"], ct, environment: environment);
        if (f.ExitCode != 0)
            return null;
        var r = await GitRunner.RunAsync(repoDir, ["rev-parse", "--verify", tracking], ct);
        return r.ExitCode == 0 ? r.Stdout.Trim() : null;
    }

    public async Task<PushResult> PushAsync(string repoDir, string commit, string branch, CancellationToken ct)
    {
        var r = await GitRunner.RunAsync(repoDir, ["push", "-q", remote, $"{commit}:refs/heads/{branch}"], ct, environment: environment);
        if (r.ExitCode == 0)
        {
            await GitRunner.RunAsync(repoDir, ["update-ref", $"refs/remotes/{remote}/{branch}", commit], ct);
            return new PushResult(PushState.Pushed, "");
        }
        var raced = r.Stderr.Contains("non-fast-forward", StringComparison.Ordinal) || r.Stderr.Contains("fetch first", StringComparison.Ordinal)
            || r.Stderr.Contains("stale info", StringComparison.Ordinal);
        return new PushResult(raced ? PushState.Raced : PushState.Failed, r.Stderr.Trim());
    }
}
