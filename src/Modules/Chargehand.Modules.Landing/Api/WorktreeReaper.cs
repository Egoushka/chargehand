using Chargehand.Kernel;

namespace Chargehand.Modules.Landing.Api;

/// <summary>A worktree the reaper may remove: where it is, the repository it belongs to, the run that owned it and the commit it started from.</summary>
public sealed record WorktreeCandidate(string Path, string Repository, string Run, string Base);

public enum ReapOutcome { Removed, Kept }

/// <param name="SnapshotRef">The ref that holds the worktree's content; set whenever a snapshot was made, also when the worktree was kept.</param>
/// <param name="Reason">Why the worktree was kept; null when removed.</param>
public sealed record ReapResult(ReapOutcome Outcome, string? SnapshotRef, string? Reason);

/// <summary>Removes a worktree only after its content is stored elsewhere and checked (ADR 0102, "Reaper"): snapshot, then verify that the
/// worktree holds nothing the snapshot does not (changed tracked files, untracked files and their content), then <c>git worktree remove</c>.
/// <c>--force</c> is used only after that check, since git refuses a worktree with untracked files otherwise. Any failure keeps the worktree.
/// Branches are never touched here.</summary>
/// <param name="afterSnapshot">Test seam: runs between the snapshot and the check.</param>
public sealed class WorktreeReaper(ISnapshotter snapshotter, Action? afterSnapshot = null)
{
    public async Task<ReapResult> ReapAsync(WorktreeCandidate worktree, CancellationToken ct)
    {
        Snapshot snapshot;
        try
        {
            snapshot = await snapshotter.SnapshotAsync(worktree.Path, worktree.Base, worktree.Run, 1, ct);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            return new ReapResult(ReapOutcome.Kept, null, $"snapshot failed: {e.Message}");
        }
        afterSnapshot?.Invoke();
        if (await Differences(worktree.Path, snapshot.Commit, ct) is { } difference)
            return new ReapResult(ReapOutcome.Kept, snapshot.Ref, difference);
        var removed = await GitRunner.RunAsync(worktree.Repository, ["worktree", "remove", "--force", worktree.Path], ct, TimeSpan.FromMinutes(2));
        return removed.ExitCode == 0
            ? new ReapResult(ReapOutcome.Removed, snapshot.Ref, null)
            : new ReapResult(ReapOutcome.Kept, snapshot.Ref, $"git worktree remove failed: {removed.Stderr.Trim()}");
    }

    /// <summary>Why the worktree holds something the snapshot does not, or null when it holds exactly the snapshot: the tree built from it now,
    /// through a temporary index and <c>add -A</c> as the snapshot was, must equal the snapshot's tree (tracked edits, untracked files and
    /// their content all show up as a different tree id).</summary>
    private static async Task<string?> Differences(string worktree, string snapshot, CancellationToken ct)
    {
        var indexDir = Directory.CreateTempSubdirectory("landing-verify-");
        try
        {
            var env = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = Path.Combine(indexDir.FullName, "index") };
            var add = await GitRunner.RunAsync(worktree, ["add", "-A"], ct, TimeSpan.FromMinutes(2), environment: env);
            var now = await GitRunner.RunAsync(worktree, ["write-tree"], ct, TimeSpan.FromMinutes(2), environment: env);
            var stored = await GitRunner.RunAsync(worktree, ["rev-parse", snapshot + "^{tree}"], ct, TimeSpan.FromMinutes(2));
            if (add.ExitCode != 0 || now.ExitCode != 0 || stored.ExitCode != 0)
                return "could not compare the worktree with its snapshot";
            return now.Stdout.Trim() == stored.Stdout.Trim() ? null : "the worktree changed after the snapshot";
        }
        finally
        {
            indexDir.Delete(recursive: true);
        }
    }
}
