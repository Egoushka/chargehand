using System.Text.Json;
using System.Text.RegularExpressions;

namespace Chargehand.Tests;

// A Dockerfile build stage that publishes this repository runs under the SDK major global.json pins: a stage on an older major fails
// `dotnet publish` with "Requested SDK version", which broke the 0.19.54 release image build.
public sealed class SdkPinTests
{
    [Fact]
    public void Every_publishing_build_stage_uses_the_sdk_major_global_json_pins()
    {
        using var global = JsonDocument.Parse(File.ReadAllText(Repo.Path("global.json")));
        var pinned = global.RootElement.GetProperty("sdk").GetProperty("version").GetString()!.Split('.')[0];

        var dockerfiles = new[] { Repo.Path("Dockerfile") }
            .Concat(Directory.GetFiles(Repo.Path("images"), "Dockerfile", SearchOption.AllDirectories));
        var stages = 0;
        foreach (var file in dockerfiles)
            foreach (Match from in Regex.Matches(File.ReadAllText(file), @"^FROM\s+mcr\.microsoft\.com/dotnet/sdk:(\d+)\S*\s+AS\s+build\b", RegexOptions.Multiline))
            {
                stages++;
                Assert.True(from.Groups[1].Value == pinned, $"{Path.GetRelativePath(Repo.Root, file)}: build stage uses SDK {from.Groups[1].Value}, global.json pins {pinned}");
            }

        Assert.True(stages >= 1, "no build stage found: the pattern no longer matches the Dockerfiles");
    }

    // global.json may pin an SDK major ahead of TargetFramework (the README quickstart installs that SDK alone), and a framework-dependent
    // tool then finds no runtime of its own major: `dnx Chargehand` ends with exit 150 unless the tool rolls forward.
    [Fact]
    public void The_tool_package_rolls_forward_to_a_later_runtime_major()
    {
        var project = System.Xml.Linq.XDocument.Load(Repo.Path("src/Chargehand.Cli/Chargehand.Cli.csproj"));
        Assert.Equal("Major", project.Descendants("RollForward").SingleOrDefault()?.Value);
    }
}
