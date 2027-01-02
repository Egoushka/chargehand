using Chargehand.Hosts.Runner;
using Chargehand.Modules.Runners.Api;
using Chargehand.Tests;

namespace Chargehand.Hosts.Runner.Tests;

public class RunnerCliTests
{
    private const string Image = "registry.example/session@sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string Egress = "registry.example/chargehand@sha256:2222222222222222222222222222222222222222222222222222222222222222";

    [Fact]
    public void A_full_command_line_parses_into_settings()
    {
        var settings = RunnerCli.Parse(["--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress, "--max-containers", "6", "--allowed-hosts", "runner.internal", "--source-roots", "/srv/checkouts,/srv/other", "--outside-networks", "stack_net", "--forwards", "4300=chargehand:4300"],
            key: "k", TextWriter.Null);
        Assert.Equal(4310, settings!.Port);
        Assert.Equal("127.0.0.1", settings.Listen);
        Assert.Equal([Image], settings.Policy.Images);
        Assert.Equal(Egress, settings.Policy.EgressImage);
        Assert.Equal(6, settings.Policy.MaxContainers);
        Assert.Equal(["runner.internal"], settings.AllowedHosts);
        Assert.Equal(["/srv/checkouts", "/srv/other"], settings.Policy.SourceRoots);
        Assert.Equal(["stack_net"], settings.Policy.OutsideNetworks);
        Assert.Equal(["4300=chargehand:4300"], settings.Policy.Forwards);
    }

    [Fact]
    public void Containers_go_under_the_runs_slice_unless_told_another_walled_one()
    {
        string[] basic = ["--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress];

        Assert.Equal("sessionload-runs.slice", RunnerCli.Parse(basic, key: "k", TextWriter.Null)!.CgroupSlice);
        Assert.Equal("/sys/fs/cgroup", RunnerCli.Parse(basic, key: "k", TextWriter.Null)!.CgroupRoot);
        Assert.Equal("/host/cgroup", RunnerCli.Parse([.. basic, "--cgroup-root", "/host/cgroup"], key: "k", TextWriter.Null)!.CgroupRoot);
        Assert.Null(RunnerCli.Parse([.. basic, "--cgroup-root", "host/cgroup"], key: "k", TextWriter.Null));
        Assert.Equal("batch.slice", RunnerCli.Parse([.. basic, "--cgroup-slice", "batch.slice"], key: "k", TextWriter.Null)!.CgroupSlice);
        var error = new StringWriter();
        Assert.Null(RunnerCli.Parse([.. basic, "--cgroup-slice", "interactive.slice"], key: "k", error));
        Assert.Contains("--cgroup-slice has an invalid value 'interactive.slice'", error.ToString());
    }

    [Fact]
    public void Service_images_are_listed_by_digest_and_a_tag_is_refused()
    {
        var service = "docker.io/library/postgres@sha256:4444444444444444444444444444444444444444444444444444444444444444";
        var settings = RunnerCli.Parse(["--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress, "--service-images", service], key: "k", TextWriter.Null);
        Assert.Equal([service], settings!.Policy.ServiceImages);
        Assert.Empty(RunnerCli.Parse(["--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress], key: "k", TextWriter.Null)!.Policy.ServiceImages!);
        var error = new StringWriter();
        Assert.Null(RunnerCli.Parse(["--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress, "--service-images", "postgres:16"], key: "k", error));
        Assert.Contains("--service-images: 'postgres:16'", error.ToString());
    }

    [Fact]
    public void The_most_a_repository_bundle_may_be_is_512_MiB_unless_the_runner_is_told_otherwise()
    {
        string[] basic = ["--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress];

        Assert.Equal(512L * 1024 * 1024, RunnerCli.Parse(basic, key: "k", TextWriter.Null)!.Policy.MaxBundleBytes);
        Assert.Equal(64L * 1024 * 1024, RunnerCli.Parse([.. basic, "--max-bundle-mb", "64"], key: "k", TextWriter.Null)!.Policy.MaxBundleBytes);
        foreach (var bad in new[] { "0", "-1", "4097", "lots" })
        {
            var error = new StringWriter();
            Assert.Null(RunnerCli.Parse([.. basic, "--max-bundle-mb", bad], key: "k", error));
            Assert.Contains($"--max-bundle-mb has an invalid value '{bad}'", error.ToString());
        }
    }

    [Fact]
    public void The_fallback_host_is_one_acceptable_host_name_and_unset_by_default()
    {
        string[] basic = ["--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress];

        Assert.Null(RunnerCli.Parse(basic, key: "k", TextWriter.Null)!.Policy.FallbackHost);
        Assert.Equal("gateway.example.test", RunnerCli.Parse([.. basic, "--fallback-host", "Gateway.Example.Test."], key: "k", TextWriter.Null)!.Policy.FallbackHost);
        Assert.Equal("bifrost", RunnerCli.Parse([.. basic, "--fallback-host", "bifrost"], key: "k", TextWriter.Null)!.Policy.FallbackHost);   // a container on the network, reached over plain http
        foreach (var bad in new[] { "8.8.8.8", "a b", "host/path" })
        {
            var error = new StringWriter();
            Assert.Null(RunnerCli.Parse([.. basic, "--fallback-host", bad], key: "k", error));
            Assert.Contains("--fallback-host has an invalid value", error.ToString());
        }
    }

    [Theory]
    [InlineData("--listen", "127.0.0.1:4310", "--egress-image", Egress)]                                   // no images
    [InlineData("--listen", "127.0.0.1:4310", "--images", Image)]                                          // no egress image
    [InlineData("--images", Image, "--egress-image", Egress)]                                              // no listen
    [InlineData("--listen", "127.0.0.1:4310", "--images", "registry.example/session:latest", "--egress-image", Egress)]   // a tag
    [InlineData("--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", "evil")]
    [InlineData("--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress, "--unknown", "x")]
    [InlineData("--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress, "--source-roots", "relative/root")]
    [InlineData("--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress, "--forwards", "not-a-forward")]
    [InlineData("--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress, "--source-roots", "/")]
    public void A_bad_command_line_prints_usage_and_returns_nothing(params string[] args)
    {
        var error = new StringWriter();
        Assert.Null(RunnerCli.Parse(args, key: "k", error));
        Assert.Contains("usage: chargehand runner", error.ToString());
    }

    [Fact]
    public void Without_a_key_it_refuses_and_says_which_variable()
    {
        var error = new StringWriter();
        Assert.Null(RunnerCli.Parse(["--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress], key: null, error));
        Assert.Contains("CHARGEHAND_RUNNER_KEY", error.ToString());
    }

    [Theory]
    [InlineData(new[] { "--listen", "127.0.0.1:4310", "--egress-image", Egress }, "--images")]
    [InlineData(new[] { "--listen", "127.0.0.1:4310", "--images", Image }, "--egress-image")]
    [InlineData(new[] { "--images", Image, "--egress-image", Egress }, "--listen")]
    [InlineData(new[] { "--listen", "nonsense", "--images", Image, "--egress-image", Egress }, "--listen")]
    [InlineData(new[] { "--listen", "127.0.0.1:4310", "--images", "registry.example/session:latest", "--egress-image", Egress }, "registry.example/session:latest")]
    [InlineData(new[] { "--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", "evil" }, "evil")]
    [InlineData(new[] { "--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress, "--unknown", "x" }, "--unknown")]
    [InlineData(new[] { "--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress, "--max-containers", "0" }, "--max-containers")]
    [InlineData(new[] { "--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress, "--source-roots", "relative/root" }, "relative/root")]
    [InlineData(new[] { "--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress, "--forwards", "not-a-forward" }, "not-a-forward")]
    [InlineData(new[] { "--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress, "--forwards" }, "--forwards")]
    public void A_bad_command_line_says_which_argument_it_rejected(string[] args, string mentions)
    {
        // The first deploy crash-looped on a tagged image reference and the runner printed only its usage line.
        var error = new StringWriter();
        Assert.Null(RunnerCli.Parse(args, key: "k", error));
        var text = error.ToString();
        var reason = text.Split('\n')[0].TrimEnd('\r');
        Assert.NotEqual(RunnerCli.Usage, reason);   // the usage line itself names every flag, so it cannot be the reason
        Assert.Contains(mentions, reason);
        Assert.Contains(RunnerCli.Usage, text);
    }

    [Fact]
    public void A_valid_command_line_with_empty_policy_lists_warns_about_each()
    {
        // Each of these is accepted and then silently refuses work later: no workspace is prepared, the egress cannot join the server's network,
        // a session cannot call the server back.
        var error = new StringWriter();
        Assert.NotNull(RunnerCli.Parse(["--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress], key: "k", error));
        var text = error.ToString();
        Assert.Contains("no --source-roots", text);
        Assert.Contains("no --outside-networks", text);
        Assert.Contains("no --forwards", text);

        var quiet = new StringWriter();
        Assert.NotNull(RunnerCli.Parse(["--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress, "--source-roots", "/srv/w", "--outside-networks", "n", "--forwards", "4300=h:4300"], key: "k", quiet));
        Assert.Equal("", quiet.ToString());
    }

    [Fact]
    public async Task At_start_the_runner_clears_helpers_a_killed_run_left_and_says_how_many()
    {
        using var dir = new TempDir();
        var script = dir.Write("docker", "#!/bin/sh\ncase \"$1\" in ps) printf 'chargehand-xfer-run1\\nchargehand-prep-run2\\n';; esac\n");
        var error = new StringWriter();
        await RunnerCli.ClearLeftoversAsync(new Chargehand.Modules.Runners.Api.DockerCliEngine("/bin/sh", [script]), error, default);
        Assert.Contains("2 leftover helper containers", error.ToString());
    }

    [Fact]
    public void Codex_homes_are_plain_absolute_directories_and_none_by_default()
    {
        string[] basic = ["--listen", "127.0.0.1:4310", "--images", Image, "--egress-image", Egress];

        Assert.Empty(RunnerCli.Parse(basic, key: "k", TextWriter.Null)!.Policy.CodexHomes!);
        Assert.Equal(["/srv/codex/a", "/srv/codex/b"], RunnerCli.Parse([.. basic, "--codex-homes", "/srv/codex/a, /srv/codex/b"], key: "k", TextWriter.Null)!.Policy.CodexHomes!);
        foreach (var bad in new[] { "relative/dir", "/srv/../etc", "/srv/a:ro", "/srv/a b" })
        {
            var error = new StringWriter();
            Assert.Null(RunnerCli.Parse([.. basic, "--codex-homes", bad], key: "k", error));
            Assert.Contains("--codex-homes", error.ToString());
        }
    }

    [Fact]
    public async Task An_engine_that_does_not_answer_at_start_is_a_note_and_not_a_reason_to_stay_down()
    {
        using var dir = new TempDir();
        var script = dir.Write("docker", "#!/bin/sh\necho 'Cannot connect to the Docker daemon' >&2\nexit 1\n");
        var error = new StringWriter();
        await RunnerCli.ClearLeftoversAsync(new Chargehand.Modules.Runners.Api.DockerCliEngine("/bin/sh", [script]), error, default);
        Assert.Contains("Cannot connect", error.ToString());
    }
}
