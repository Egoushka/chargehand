using System.Diagnostics;
using Chargehand.Contracts;
using Chargehand.TestEnvironment;

namespace Chargehand.Modules.Intake.Tests;

/// <summary>A temporary directory that can hold one committed repository.</summary>
internal sealed class TempRoot : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("chargehand-test-").FullName;

    /// <summary>A checkout under the root with one committed README.</summary>
    public RepositoryRef GitRepo()
    {
        var path = System.IO.Path.Combine(Path, "repo");
        return new RepositoryRef(path, GitTemplate.Copy("intake-repo", path, root =>
        {
            GitTemplate.Init(root, branch: null);
            File.WriteAllText(System.IO.Path.Combine(root, "README.md"), "hello\n");
            Run(root, "add", "README.md");
            Run(root, "-c", "user.name=t", "-c", "user.email=t@example.com", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "init");
            return Run(root, "rev-parse", "HEAD").Trim();
        }));
    }

    public static string Run(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0 ? output : throw new InvalidOperationException($"git {string.Join(' ', args)} failed");
    }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
