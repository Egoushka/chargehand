using Chargehand.Kernel;

namespace Chargehand.Modules.Landing.Api;

/// <summary>The outcome of merging two commits in memory. <see cref="Files"/> lists the conflicted paths.</summary>
public sealed record MergePrediction(bool Clean, IReadOnlyList<string> Files);

/// <summary>Predicts a conflict with <c>git merge-tree --write-tree --name-only</c>: a real three-way merge, so it finds the conflicts that
/// disjoint file sets hide (ADR 0102, "Conflict prediction"). Nothing in the repository's worktree or refs changes.</summary>
public static class MergePredictor
{
    public static async Task<MergePrediction> PredictAsync(string repo, string left, string right, CancellationToken ct)
    {
        var r = await GitRunner.RunAsync(repo, ["merge-tree", "--write-tree", "--name-only", "--no-messages", left, right], ct, TimeSpan.FromMinutes(2));
        if (r.ExitCode == 0)
            return new MergePrediction(true, []);
        if (r.ExitCode != 1)
            throw new InvalidOperationException($"git merge-tree failed: {r.Stderr.Trim()}");
        // First line is the tree oid; the lines after it, up to the first blank one, are the conflicted paths.
        var files = r.Stdout.Split('\n').Skip(1).TakeWhile(l => l.Length > 0).Distinct().Order(StringComparer.Ordinal).ToList();
        return new MergePrediction(false, files);
    }
}
