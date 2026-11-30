using Chargehand.Bench;

namespace Chargehand.Tests;

/// <summary>The Harbor export (cycle B spec, decision 1): each task gets instruction.md, a Dockerfile at the parent commit and a test.sh that applies the oracle and writes the reward.</summary>
public sealed class ReplayHarborTests : IDisposable
{
    private readonly TempDir _dir = new();

    [Fact]
    public void ATaskIsWrittenInHarborsLayout()
    {
        var set = Path.Combine(_dir.Path, "set");
        Directory.CreateDirectory(Path.Combine(set, "oracle", "t1", "tests"));
        File.WriteAllText(Path.Combine(set, "oracle", "t1", "tests", "CalcTests.cs"), "class CalcTests { }\n");
        var repo = new BenchRepository("lib", "dotnet", "https://example.com/org/lib.git", new string('a', 40), "MIT", ["dotnet", "test"]);
        var task = new BenchTask("t1", "lib", "replay", "S", "Make Add add.", new BenchAcceptance(Script: "accept/t1.sh"));
        var taskSet = new TaskSet(TaskSet.SchemaId, "s", null, [repo], [task]);
        var manifest = new ReplayManifest(ReplayManifest.SchemaId, "s", repo.Url, [new ReplayEntry("t1", 7, new string('b', 40), new string('c', 40), ["tests"], [new ReplayFile("tests/CalcTests.cs", ReplayFile.Write, null)], "accept/t1.sh")]);

        var written = ReplayHarbor.Export(taskSet, manifest, set, Path.Combine(_dir.Path, "out"));

        Assert.Equal(["t1"], written);
        var root = Path.Combine(_dir.Path, "out", "t1");
        Assert.Contains("Make Add add.", File.ReadAllText(Path.Combine(root, "instruction.md")));
        var docker = File.ReadAllText(Path.Combine(root, "environment", "Dockerfile"));
        Assert.Contains(new string('b', 40), docker);
        Assert.DoesNotContain(new string('c', 40), docker);
        var test = File.ReadAllText(Path.Combine(root, "tests", "test.sh"));
        Assert.Contains("/tests/oracle/tests/CalcTests.cs", test);
        Assert.Contains("/logs/verifier/reward.txt", test);
        Assert.True(File.Exists(Path.Combine(root, "tests", "oracle", "tests", "CalcTests.cs")));
    }

    public void Dispose() => _dir.Dispose();
}
