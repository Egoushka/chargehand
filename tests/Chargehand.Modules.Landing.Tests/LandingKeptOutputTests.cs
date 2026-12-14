using Chargehand.Modules.Landing.Api;
using Chargehand.Tests;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>chargehand#1274: the verdict carries 40 lines; the whole output of a failed check is kept where the verdict says.</summary>
public sealed class LandingKeptOutputTests
{
    [Fact]
    public async Task A_failed_check_keeps_its_whole_output_and_the_verdict_names_the_file()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var dir = new TempDir();
        using var kept = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "red.sh"), "i=0\nwhile [ $i -lt 100 ]; do i=$((i+1)); echo line $i; done\nexit 1\n");
        File.WriteAllText(Path.Combine(dir.Path, "green.sh"), "echo fine\n");
        var runner = new ProcessCheckRunner { OutputDir = Path.Combine(kept.Path, "outputs") };
        var env = new Dictionary<string, string> { ["LAND_REPO"] = "o/r", ["LAND_TREE"] = "0123456789abcdef0123" };

        var red = await runner.RunAsync(dir.Path, new LandingCheck("unit/all", "sh red.sh"), env, CancellationToken.None);
        Assert.False(red.Passed);
        var path = red.Tail.Split('\n')[^1].Replace("full output: ", "", StringComparison.Ordinal);
        Assert.True(File.Exists(path), "the verdict names a file that exists");
        Assert.Contains("0123456789ab-unit_all.log", path, StringComparison.Ordinal);
        Assert.Contains("line 1\n", File.ReadAllText(path), StringComparison.Ordinal);   // the tail holds only the last 40 lines; the file holds the first too
        Assert.DoesNotContain("line 1\n", red.Tail, StringComparison.Ordinal);

        var green = await runner.RunAsync(dir.Path, new LandingCheck("ok", "sh green.sh"), env, CancellationToken.None);
        Assert.True(green.Passed);
        Assert.Single(Directory.GetFiles(Path.Combine(kept.Path, "outputs")));
    }
}
