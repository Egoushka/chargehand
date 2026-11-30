using System.Text;

namespace Chargehand.Bench;

/// <summary>Writes a replay set in Harbor's task layout (<c>instruction.md</c>, <c>environment/Dockerfile</c>, <c>tests/test.sh</c>) so the same tasks can run on both runners for the cross-check of
/// cycle B spec decision 1. The oracle files go to <c>tests/oracle/</c>; <c>test.sh</c> puts them on the checkout, runs the repository's test command and writes the reward Harbor reads.</summary>
public static class ReplayHarbor
{
    private static readonly Dictionary<string, string> Bases = new(StringComparer.Ordinal)
    {
        ["dotnet"] = "mcr.microsoft.com/dotnet/sdk:9.0",
        ["node"] = "node:22",
        ["python"] = "python:3.13",
    };

    public static IReadOnlyList<string> Export(TaskSet set, ReplayManifest manifest, string setDirectory, string outDirectory, IReadOnlyCollection<string>? only = null)
    {
        var written = new List<string>();
        foreach (var task in set.Tasks.Where(t => only is null || only.Contains(t.Id)))
        {
            var repo = set.Repositories.First(r => r.Name == task.Repository);
            var entry = manifest.Tasks.First(e => e.Id == task.Id);
            if (!Bases.TryGetValue(repo.Ecosystem, out var image))
                throw new BenchException($"task {task.Id}: no Harbor base image for ecosystem {repo.Ecosystem}");
            var dir = Path.Combine(outDirectory, task.Id);
            Directory.CreateDirectory(Path.Combine(dir, "environment"));
            Directory.CreateDirectory(Path.Combine(dir, "tests"));
            File.WriteAllText(Path.Combine(dir, "instruction.md"), task.Goal.TrimEnd() + "\n");
            File.WriteAllText(Path.Combine(dir, "environment", "Dockerfile"),
                $"FROM {image}\nRUN git --version >/dev/null 2>&1 || (apt-get update && apt-get install -y --no-install-recommends git && rm -rf /var/lib/apt/lists/*)\nRUN git clone {repo.Url} /workspace && git -C /workspace checkout --quiet {entry.Parent}\nWORKDIR /workspace\n");
            var sh = new StringBuilder("#!/bin/bash\nset -u\ncd /workspace\n");
            foreach (var f in entry.Oracle)
            {
                var source = Path.Combine(setDirectory, "oracle", task.Id, f.Path);
                if (f.Change == ReplayFile.Delete) { sh.Append("rm -f ").AppendLine(Quote(f.Path)); continue; }
                var copy = Path.Combine(dir, "tests", "oracle", f.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(source, copy, overwrite: true);
                sh.Append("mkdir -p ").AppendLine(Quote(Path.GetDirectoryName(f.Path)?.Replace('\\', '/') is { Length: > 0 } d ? d : "."));
                sh.Append("cp ").Append(Quote("/tests/oracle/" + f.Path)).Append(' ').AppendLine(Quote(f.Path));
            }
            sh.AppendLine("mkdir -p /logs/verifier");
            sh.AppendLine("if " + string.Join(" ", repo.Test.Select(Quote)) + "; then echo 1 > /logs/verifier/reward.txt; else echo 0 > /logs/verifier/reward.txt; fi");
            File.WriteAllText(Path.Combine(dir, "tests", "test.sh"), sh.ToString());
            written.Add(task.Id);
        }
        return written;
    }

    private static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";
}
