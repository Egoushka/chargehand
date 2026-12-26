using Chargehand.Kernel;
using Chargehand.TestEnvironment;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>A bare <c>remote.git</c> with one commit on main, and the clone that pushed it, copied from a template for each case.</summary>
internal static class SeededRemote
{
    private static readonly Dictionary<string, string> Identity = new()
    {
        ["GIT_AUTHOR_NAME"] = "agent",
        ["GIT_AUTHOR_EMAIL"] = "agent@example.invalid",
        ["GIT_COMMITTER_NAME"] = "agent",
        ["GIT_COMMITTER_EMAIL"] = "agent@example.invalid",
    };

    /// <summary>Makes <c>remote.git</c> and the clone <paramref name="clone"/> under <paramref name="destination"/>, the commit holding <paramref name="files"/>.</summary>
    public static void Copy(string destination, string clone, params (string File, string Content)[] files)
    {
        var key = $"seeded-remote\0{clone}\0{string.Join('\0', files.Select(f => f.File + '\0' + f.Content))}";
        GitTemplate.Copy(key, destination, root =>
        {
            var remote = GitTemplate.Init(Path.Combine(root, "remote.git"), bare: true);
            var seed = Path.Combine(root, clone);
            Git(root, "clone", "-q", remote, seed);
            foreach (var (file, content) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(seed, file))!);
                File.WriteAllText(Path.Combine(seed, file), content);
            }
            Git(seed, "add", "-A");
            Git(seed, "commit", "-q", "-m", "base");
            Git(seed, "push", "-q", "origin", "HEAD:refs/heads/main");
            return true;
        });
    }

    private static void Git(string dir, params string[] args)
    {
        var r = GitRunner.RunAsync(dir, args, CancellationToken.None, environment: Identity).GetAwaiter().GetResult();
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', args)}: {r.Stderr}");
    }
}
