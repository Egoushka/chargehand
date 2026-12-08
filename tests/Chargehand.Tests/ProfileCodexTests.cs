using Chargehand.Config;
using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Sessions.Api;

namespace Chargehand.Tests;

/// <summary>ADR 0109: <c>driven.agent</c> and the <c>codex</c> block select Codex for driven sessions; a profile without them is unchanged.</summary>
public class ProfileCodexTests
{
    private static Profile Load(string json)
    {
        using var dir = new TempDir();
        return Profile.Load(dir.Write("local.json", json));
    }

    private static ChargehandException Refused(string json) => Assert.Throws<ChargehandException>(() => Load(json));

    [Fact]
    public void A_profile_with_the_codex_agent_and_a_subscription_home_loads()
    {
        var profile = Load("""{"schema":"profile/v1","driven":{"agent":"codex"},"codex":{"version":"0.1.0","home":"/srv/codex-home","model":"gpt-5"}}""");
        Assert.Equal("codex", profile.Driven!.Agent);
        Assert.Equal(new CodexSettings("0.1.0", "/srv/codex-home", null, "gpt-5"), profile.Codex);
        Assert.True(profile.Codex!.IsSubscription);
    }

    [Fact]
    public void An_api_key_secret_is_a_credential_and_not_a_subscription()
    {
        var codex = Load("""{"schema":"profile/v1","driven":{"agent":"codex"},"codex":{"version":"0.1.0","api_key_secret":"codex-key"}}""").Codex!;
        Assert.Equal("codex-key", codex.ApiKeySecret);
        Assert.False(codex.IsSubscription);
    }

    [Fact]
    public void A_profile_without_an_agent_keeps_claude_code_and_no_codex_block()
    {
        var profile = Load("""{"schema":"profile/v1","driven":{"enabled":true}}""");
        Assert.Null(profile.Driven!.Agent);
        Assert.Null(profile.Codex);
        Assert.Null(Load("""{"schema":"profile/v1","driven":{"agent":"claude_code"}}""").Codex);
    }

    [Fact]
    public void A_codex_block_alone_loads_while_the_agent_stays_claude_code() =>
        Assert.NotNull(Load("""{"schema":"profile/v1","codex":{"version":"0.1.0","home":"/srv/codex-home"}}""").Codex);

    [Theory]
    [InlineData("""{"schema":"profile/v1","driven":{"agent":"codex"}}""", "no codex block")]
    [InlineData("""{"schema":"profile/v1","driven":{"agent":"gemini"},"codex":{"version":"1","home":"/h"}}""", "driven.agent 'gemini'")]
    [InlineData("""{"schema":"profile/v1","codex":{"home":"/srv/codex-home"}}""", "codex.version is required")]
    [InlineData("""{"schema":"profile/v1","codex":{"version":" ","home":"/srv/codex-home"}}""", "codex.version is required")]
    [InlineData("""{"schema":"profile/v1","codex":{"version":"1","home":"/h","api_key_secret":"k"}}""", "both home and api_key_secret")]
    [InlineData("""{"schema":"profile/v1","codex":{"version":"1"}}""", "needs a credential")]
    [InlineData("""{"schema":"profile/v1","codex":{"version":"1","home":""}}""", "needs a credential")]
    [InlineData("""{"schema":"profile/v1","codex":{"version":"1","home":"/srv/a:/etc"}}""", "codex.home")]
    [InlineData("""{"schema":"profile/v1","codex":{"version":"1","home":"relative/dir"}}""", "codex.home")]
    public void An_unusable_codex_setup_is_refused_naming_the_key(string json, string message)
    {
        var error = Refused(json);
        Assert.Equal(ErrorCode.InvalidRequest, error.Code);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(error.Action));
    }

    [Fact]
    public void A_missing_home_directory_is_not_checked_at_load() =>
        Assert.Equal("/nonexistent/codex-home", Load("""{"schema":"profile/v1","codex":{"version":"1","home":"/nonexistent/codex-home"}}""").Codex!.Home);
}
