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

    // A session image without the pinned SDK makes `dotnet` refuse this repository, and workers answered by downgrading or deleting global.json (#1343).
    // The image keeps its older base for the net10.0 runtime, so the pinned SDK comes from the build stage and the image build proves it resolves.
    [Fact]
    public void The_session_image_carries_the_pinned_sdk_and_proves_it_against_global_json()
    {
        var dockerfile = File.ReadAllText(Repo.Path("images/session/Dockerfile"));
        var final = dockerfile[dockerfile.LastIndexOf("\nFROM ", StringComparison.Ordinal)..];

        Assert.Contains("COPY --from=build /usr/share/dotnet /usr/share/dotnet", final, StringComparison.Ordinal);
        Assert.Contains("COPY global.json /tmp/sdk-pin/", final, StringComparison.Ordinal);
        Assert.Matches(@"RUN cd /tmp/sdk-pin && dotnet --version && dotnet --list-runtimes \| grep -q '\^Microsoft\.NETCore\.App 10", final);
    }
}
