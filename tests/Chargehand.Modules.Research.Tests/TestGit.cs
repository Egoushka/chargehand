using System.Diagnostics;
using Chargehand.TestEnvironment;

namespace Chargehand.Modules.Research.Tests;

internal sealed record TempRepo(string Path, string Commit);

internal static class TestGit
{
    public static TempRepo Repo(string root, string relative = "repo")
    {
        var path = Path.Combine(root, relative);
        var commit = GitTemplate.Copy("workspace-repo", path, dir =>
        {
            GitTemplate.Init(dir, branch: null);
            File.WriteAllText(Path.Combine(dir, "README.md"), "hello\n");
            Git(dir, "add", "README.md");
            Git(dir, "-c", "user.name=t", "-c", "user.email=t@example.com", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "init");
            return Git(dir, "rev-parse", "HEAD").Trim();
        });
        return new(path, commit);
    }

    public static void SetOrigin(TempRepo repo, string url) => Git(repo.Path, "remote", "add", "origin", url);

    public static TempRepo Commit(TempRepo repo, params string[] files)
    {
        Git(repo.Path, ["add", "-f", "--", .. files]);
        Git(repo.Path, "-c", "user.name=t", "-c", "user.email=t@example.com", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "add");
        return repo with { Commit = Git(repo.Path, "rev-parse", "HEAD").Trim() };
    }

    public static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0 ? output : throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {error}");
    }
}
