using System.Text.Json;
using Chargehand.Modules.Runners.Api;

namespace Chargehand.Modules.Runners.Tests;

/// <summary>ADR 0109: a remote caller names a Codex home by host path, so the runner starts only one it is configured with.</summary>
public sealed class RunnerPolicyCodexTests
{
    private const string Image = "registry.example/session@sha256:0000000000000000000000000000000000000000000000000000000000000000";

    private static RunnerStart Start(string? codexHome) =>
        new("run1", Image, "chargehand-work-run1", "chargehand-out-run1", "chargehand-net-b1", [], 1024, 1, 64, ["session"], CodexHome: codexHome);

    private static RunnerPolicy Policy(params string[]? homes) => new([Image], "egress@sha256:" + new string('1', 64), CodexHomes: homes);

    [Fact]
    public void A_start_without_a_codex_home_is_unaffected() => Assert.Null(Policy().RefuseStart(Start(null)));

    [Fact]
    public void A_codex_home_the_runner_is_configured_with_starts() => Assert.Null(Policy("/srv/codex-home").RefuseStart(Start("/srv/codex-home")));

    [Theory]
    [InlineData("/srv/codex-home/")]
    [InlineData("/srv/codex-home/../other")]
    [InlineData("/etc")]
    public void Any_other_path_is_refused(string path) => Assert.Contains("--codex-homes", Policy("/srv/codex-home").RefuseStart(Start(path)));

    [Fact]
    public void A_runner_with_no_codex_homes_refuses_every_one() => Assert.NotNull(Policy().RefuseStart(Start("/srv/codex-home")));

    [Fact]
    public void The_field_crosses_the_wire_and_is_left_out_when_absent()
    {
        var json = JsonSerializer.Serialize(Start("/srv/codex-home"), RunnerJsonContext.Default.RunnerStart);
        Assert.Equal("/srv/codex-home", JsonSerializer.Deserialize(json, RunnerJsonContext.Default.RunnerStart)!.CodexHome);
        Assert.DoesNotContain("odex", JsonSerializer.Serialize(Start(null), RunnerJsonContext.Default.RunnerStart));
    }
}
