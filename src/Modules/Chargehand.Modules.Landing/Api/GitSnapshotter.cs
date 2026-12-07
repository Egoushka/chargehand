using Chargehand.Kernel;

namespace Chargehand.Modules.Landing.Api;

/// <summary>A worktree's content stored as a commit and kept under <see cref="Ref"/>.</summary>
public sealed record Snapshot(string Commit, string Ref);

/// <summary>Stores a worktree as a commit on its base without touching the worktree's own index or <c>HEAD</c> (ADR 0102, "Snapshot"): a
/// temporary index (<c>GIT_INDEX_FILE</c>), <c>git add -A</c> (which honours <c>.gitignore</c>), <c>write-tree</c>, <c>commit-tree</c>,
/// then a ref <c>refs/snapshots/&lt;run&gt;/&lt;seq&gt;</c> so the work exists somewhere other than the worktree.</summary>
/// <param name="identity">Extra environment for the commit (author and committer), on top of the caller's; none uses git's own config.</param>
public interface ISnapshotter
{
    Task<Snapshot> SnapshotAsync(string worktree, string baseCommit, string run, int seq, CancellationToken ct);
}

public sealed class GitSnapshotter(IReadOnlyDictionary<string, string>? identity = null) : ISnapshotter
{
    public async Task<Snapshot> SnapshotAsync(string worktree, string baseCommit, string run, int seq, CancellationToken ct)
    {
        if (run.Length == 0 || run.Contains("..") || run.Any(c => !(char.IsLetterOrDigit(c) || c is '-' or '_' or '.')))
            throw new ArgumentException("run is not a safe ref component", nameof(run));
        var indexDir = Directory.CreateTempSubdirectory("landing-index-");
        try
        {
            var env = new Dictionary<string, string>(identity ?? new Dictionary<string, string>()) { ["GIT_INDEX_FILE"] = Path.Combine(indexDir.FullName, "index") };
            await RunAsync(worktree, ["add", "-A"], env, ct);
            var tree = (await RunAsync(worktree, ["write-tree"], env, ct)).Trim();
            var commit = (await RunAsync(worktree, ["commit-tree", tree, "-p", baseCommit, "-m", $"snapshot {run}/{seq}"], env, ct)).Trim();
            var reference = $"refs/snapshots/{run}/{seq}";
            await RunAsync(worktree, ["update-ref", reference, commit], env, ct);
            return new Snapshot(commit, reference);
        }
        finally
        {
            indexDir.Delete(recursive: true);
        }
    }

    private static async Task<string> RunAsync(string dir, string[] args, IReadOnlyDictionary<string, string> env, CancellationToken ct)
    {
        var r = await GitRunner.RunAsync(dir, args, ct, TimeSpan.FromMinutes(2), environment: env);
        return r.ExitCode == 0 ? r.Stdout : throw new InvalidOperationException($"git {args[0]} failed: {r.Stderr.Trim()}");
    }
}
