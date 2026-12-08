using Chargehand.Modules.Runners.Api;

namespace Chargehand.Modules.Sessions.Tests;

/// <summary>ADR 0109: a Codex session's container gets the host's <c>codex login</c> directory as its state directory, and nothing else changes.</summary>
public class ContainerTemplateCodexTests
{
    private const string Digest = "0000000000000000000000000000000000000000000000000000000000000000";

    private static ContainerSpec Spec(string? codexHome = null, Dictionary<string, string>? env = null) =>
        new("run-1", $"registry.example/session@sha256:{Digest}", "work-run-1", "out-run-1", "net-batch-1",
            env ?? new Dictionary<string, string> { ["HTTPS_PROXY"] = "http://egress:3128" },
            MemoryMb: 4096, Cpus: 2, Pids: 512, Command: ["chargehand-session", "--run", "run-1"], CodexHome: codexHome);

    [Fact]
    public void A_codex_home_is_mounted_read_write_and_codex_home_is_pinned_to_it()
    {
        var args = ContainerTemplate.RunArgs(Spec("/srv/codex-home"), "/tmp/env-file");
        var pairs = args.Zip(args.Skip(1)).ToList();
        Assert.Contains(("-v", "/srv/codex-home:/codex-home"), pairs);
        Assert.Contains(("-e", "CODEX_HOME=/codex-home"), pairs);
        Assert.DoesNotContain(args, a => a.EndsWith(":ro", StringComparison.Ordinal));
    }

    [Fact]
    public void A_spec_without_a_codex_home_has_no_codex_mount_or_variable()
    {
        var args = ContainerTemplate.RunArgs(Spec(), "/tmp/env-file");
        Assert.DoesNotContain(args, a => a.Contains("codex", StringComparison.OrdinalIgnoreCase) || a.Contains("CODEX", StringComparison.Ordinal));
        Assert.Equal(args, ContainerTemplate.RunArgs(Spec(codexHome: null), "/tmp/env-file"));
    }

    [Theory]
    [InlineData("relative/codex")]
    [InlineData("/")]
    [InlineData("/srv/../etc")]
    [InlineData("/srv/./codex")]
    [InlineData("/srv/codex:/etc")]
    [InlineData("/srv/codex,readonly")]
    [InlineData("/srv/my codex")]
    [InlineData("/srv/codex\n")]
    [InlineData("")]
    public void A_codex_home_that_is_not_a_plain_absolute_path_is_refused(string path) =>
        Assert.Throws<ArgumentException>(() => ContainerTemplate.RunArgs(Spec(path), "/tmp/env-file"));

    [Fact]
    public void The_codex_variable_names_are_allowed_and_an_unlisted_codex_name_is_not()
    {
        var env = new Dictionary<string, string> { ["CODEX_HOME"] = "/codex-home", ["CODEX_API_KEY"] = "k", ["CHARGEHAND_AGENT"] = "codex" };
        Assert.Equal(["CHARGEHAND_AGENT=codex", "CODEX_API_KEY=k", "CODEX_HOME=/codex-home"], ContainerTemplate.EnvFileLines(env));
        Assert.Throws<ArgumentException>(() => ContainerTemplate.EnvFileLines(new Dictionary<string, string> { ["CODEX_SANDBOX"] = "none" }));
    }

    [Fact]
    public void The_codex_home_variable_is_never_the_callers_to_set()
    {
        Assert.Throws<ArgumentException>(() => ContainerTemplate.EnvFileLines(new Dictionary<string, string> { ["CODEX_HOME"] = "/etc" }));
        Assert.Throws<ArgumentException>(() => ContainerTemplate.RunArgs(Spec(env: new() { ["CODEX_HOME"] = "/codex-home" }), "/tmp/env-file"));
    }
}
