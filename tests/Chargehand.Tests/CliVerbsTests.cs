namespace Chargehand.Tests;

/// <summary>The verbs that are dispatched before the profile loads, and one that is hidden, must be wired in <c>Program.cs</c>: a verb that is only defined in a
/// library prints the usage and exits 2, and nothing else notices (ADR 0039's session image found out that way). Each starts the built CLI.</summary>
public class CliVerbsTests
{
    // Each verb is given too little to work with, so it stops at once with a complaint only its own code prints.
    [Theory]
    [InlineData("verify", "usage: chargehand verify <")]
    [InlineData("egress", "usage: chargehand egress ")]
    [InlineData("runner", "usage: chargehand runner ")]
    [InlineData("session", "task.json", "--out", "absent")]
    [InlineData("verify-branch", "usage: chargehand verify-branch ")]
    [InlineData("incident", "usage: chargehand incident ")]
    [InlineData("release-notes", "usage: chargehand release-notes ")]
    [InlineData("setup-prompt", "usage: chargehand setup-prompt ", "--bad")]
    public void A_profile_free_verb_is_dispatched_in_the_cli(string verb, string ownComplaint, params string[] args)
    {
        var (code, _, error) = CliEntryTests.Run([verb, .. args]);

        Assert.True(code == 2, $"exit {code}; stderr: {error}");
        Assert.Contains(ownComplaint, error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("egress")]
    [InlineData("runner")]
    [InlineData("runs")]
    [InlineData("incident")]
    [InlineData("release-notes")]
    [InlineData("setup-prompt")]
    public void A_verb_a_person_types_is_in_the_usage(string verb)
    {
        var (code, _, error) = CliEntryTests.Run([]);

        Assert.Equal(2, code);
        Assert.Contains($"\n  {verb} ", error.Replace("\r\n", "\n"), StringComparison.Ordinal);
    }
}
