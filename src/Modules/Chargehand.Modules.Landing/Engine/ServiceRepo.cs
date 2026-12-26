using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>The result of merging two commits in memory: the tree when clean, else the conflicted paths.</summary>
internal sealed record MergeOutcome(bool Clean, string Tree, IReadOnlyList<string> Files);

/// <summary>One repository's bare store in the landing service: <c>refs/heads/&lt;branch&gt;</c> is the service's main. Every method is plain git
/// with arguments (never a shell) and no deadline: a long run is a long run, not a failure.</summary>
internal sealed class ServiceRepo(string dir, string branch)
{
    public string Dir { get; } = dir;

    public string Branch { get; } = branch;

    public string MainRef => $"refs/heads/{Branch}";

    public async Task<string> GitAsync(CancellationToken ct, params string[] args)
    {
        var r = await TryAsync(null, ct, args);
        return r.ExitCode == 0 ? r.Stdout : throw new InvalidOperationException($"git {args[0]} failed: {r.Stderr.Trim()}");
    }

    public Task<GitRunResult> TryAsync(IReadOnlyDictionary<string, string>? env, CancellationToken ct, params string[] args) =>
        GitRunner.RunAsync(Dir, args, ct, environment: env);

    public async Task<string> MainAsync(CancellationToken ct) => (await GitAsync(ct, "rev-parse", "--verify", MainRef)).Trim();

    public async Task<bool> HasCommitAsync(string commit, CancellationToken ct) =>
        (await TryAsync(null, ct, "cat-file", "-e", commit + "^{commit}")).ExitCode == 0;

    public async Task<bool> IsAncestorAsync(string ancestor, string descendant, CancellationToken ct) =>
        (await TryAsync(null, ct, "merge-base", "--is-ancestor", ancestor, descendant)).ExitCode == 0;

    public async Task<string> MergeBaseAsync(string a, string b, CancellationToken ct) => (await GitAsync(ct, "merge-base", a, b)).Trim();

    public async Task<string> TreeAsync(string commit, CancellationToken ct) => (await GitAsync(ct, "rev-parse", commit + "^{tree}")).Trim();

    public async Task<int> CountAsync(string range, CancellationToken ct) => int.Parse((await GitAsync(ct, "rev-list", "--count", range)).Trim(), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A real three-way merge of two commits (git finds the merge base), written as a tree without touching any ref or worktree.</summary>
    public async Task<MergeOutcome> MergeAsync(string left, string right, CancellationToken ct)
    {
        var r = await TryAsync(null, ct, "merge-tree", "--write-tree", "--name-only", "--no-messages", left, right);
        if (r.ExitCode is not (0 or 1))
            throw new InvalidOperationException($"git merge-tree failed: {r.Stderr.Trim()}");
        var lines = r.Stdout.Split('\n');
        if (r.ExitCode == 0)
            return new MergeOutcome(true, lines[0].Trim(), []);
        var files = lines.Skip(1).TakeWhile(l => l.Length > 0).Distinct().Order(StringComparer.Ordinal).ToList();
        return new MergeOutcome(false, "", files);
    }

    public async Task<string> CommitTreeAsync(string tree, string parent, string message, IReadOnlyDictionary<string, string> env, CancellationToken ct)
    {
        var r = await TryAsync(env, ct, "commit-tree", tree, "-p", parent, "-m", message);
        return r.ExitCode == 0 ? r.Stdout.Trim() : throw new InvalidOperationException($"git commit-tree failed: {r.Stderr.Trim()}");
    }

    /// <summary>Moves the service's main from <paramref name="old"/> to <paramref name="next"/> only if it is still <paramref name="old"/>.</summary>
    public async Task<bool> AdvanceAsync(string next, string old, CancellationToken ct) =>
        (await TryAsync(null, ct, "update-ref", MainRef, next, old)).ExitCode == 0;

    public async Task SetRefAsync(string name, string commit, CancellationToken ct) => await GitAsync(ct, "update-ref", name, commit);

    public Task<string> DiffAsync(string from, string to, CancellationToken ct) =>
        GitAsync(ct, "-c", "core.quotePath=false", "diff", "--no-color", "--no-ext-diff", "--no-renames", "-U0", from, to);

    /// <summary>The content of the file at <paramref name="path"/> in <paramref name="commit"/>; null when the commit has no file there.</summary>
    public async Task<string?> ContentAsync(string commit, string path, CancellationToken ct) =>
        await TryAsync(null, ct, "cat-file", "blob", $"{commit}:{path}") is { ExitCode: 0 } found ? found.Stdout : null;

    public async Task<IReadOnlyList<string>> ChangedAsync(string from, string to, CancellationToken ct) =>
        (await GitAsync(ct, "-c", "core.quotePath=false", "diff", "--name-only", "--no-renames", from, to)).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The newest commit in <c>from..to</c> that touched any of <paramref name="files"/>, as "short-sha subject": the other change a conflict is with.</summary>
    public async Task<string> OtherChangeAsync(string from, string to, IReadOnlyList<string> files, CancellationToken ct)
    {
        string[] args = ["log", "-1", "--format=%h %s", $"{from}..{to}", "--", .. files];
        var r = await TryAsync(null, ct, args);
        return r.ExitCode == 0 ? r.Stdout.Trim() : "";
    }

    public async Task<string> MessageAsync(string commit, CancellationToken ct) => (await GitAsync(ct, "log", "-1", "--format=%B", commit)).TrimEnd();

    /// <summary>The author of <paramref name="commit"/> as the environment <c>commit-tree</c> reads, so a landed commit keeps who wrote it.</summary>
    public async Task<Dictionary<string, string>> AuthorEnvAsync(string commit, CancellationToken ct)
    {
        var f = (await GitAsync(ct, "log", "-1", "--format=%an%n%ae%n%aI", commit)).Split('\n');
        return new() { ["GIT_AUTHOR_NAME"] = f[0], ["GIT_AUTHOR_EMAIL"] = f[1], ["GIT_AUTHOR_DATE"] = f[2] };
    }

    /// <summary>A checkout of <paramref name="commit"/> at a path that stays the same for a repository and a label (<c>merged</c> or <c>main</c>, with the
    /// lane's prefix): the landings of one lane are serialized, so the directory is free. It is made again each time and no git command runs inside the
    /// old one: what a run left there (build output, a replaced <c>.git</c> naming its own configuration) reaches neither the next run nor the service.</summary>
    public async Task<string> CheckoutAsync(string root, string repoName, string commit, string label, CancellationToken ct)
    {
        var dir = Path.Combine(root, "work", repoName.Replace('/', '_'), label);
        // Removing also clears what a git killed in the middle left (a lock, a locked entry): every later checkout here would fail with the old files in place.
        await WorktreeRemoveAsync(dir, ct);
        Directory.CreateDirectory(Path.GetDirectoryName(dir)!);
        await WorktreeAddAsync(dir, commit, ct);
        return dir;
    }

    /// <summary>Git in a checkout that a run of the change's code could write: told where its git directory and files are, so nothing in the checkout
    /// is read to find them, and with no hook or file watcher it could have named.</summary>
    internal static Task<GitRunResult> InCheckoutAsync(string admin, string dir, CancellationToken ct, params string[] args) =>
        GitRunner.RunAsync(dir, ["--git-dir=" + admin, "--work-tree=" + dir, "-c", "core.fsmonitor=false", "-c", "core.hooksPath=/dev/null", .. args], ct);

    /// <summary>The git directory this store keeps for the checkout at <paramref name="dir"/>. Null when there is none, or when the checkout's <c>.git</c>
    /// file or the directory it names no longer say what git wrote: git would then read configuration that a run in the checkout may have chosen.</summary>
    internal string? AdminDirOf(string dir)
    {
        var link = Path.Combine(dir, ".git");
        if (!File.Exists(link) || new FileInfo(link).LinkTarget is not null || File.ReadAllText(link).Trim() is not ['g', 'i', 't', 'd', 'i', 'r', ':', ' ', .. var named])
            return null;
        var admin = Path.Combine(Dir, "worktrees", Path.GetFileName(named));
        string back = Path.Combine(admin, "gitdir"), common = Path.Combine(admin, "commondir");
        if (!File.Exists(back) || !File.Exists(common) || File.ReadAllText(common).Trim() != "../..")
            return null;
        return SameDirectory(Path.GetDirectoryName(File.ReadAllText(back).Trim())!, dir) && SameDirectory(named, admin) ? admin : null;
    }

    private static bool SameDirectory(string a, string b) => LinuxCalls.RealPath(a) is { } real && real == LinuxCalls.RealPath(b);

    public Task WorktreeAddAsync(string path, string commit, CancellationToken ct) => GitAsync(ct, "worktree", "add", "-q", "--detach", path, commit);

    public async Task WorktreeRemoveAsync(string path, CancellationToken ct)
    {
        // A git killed inside `worktree add` leaves its entry locked, and a locked entry is neither removed nor pruned: no checkout could be made here again.
        await TryAsync(null, ct, "worktree", "unlock", path);
        await TryAsync(null, ct, "worktree", "remove", "--force", path);
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
        await TryAsync(null, ct, "worktree", "prune");
    }
}
