using Chargehand.Onboarding;

namespace Chargehand.Tests;

/// <summary>chargehand setup-prompt: the repository and profile it names, the steps it asks the AI to run, and its usage errors.</summary>
public class SetupPromptCliTests
{
    private static (int Code, string Output, string Error) Run(TempDir dir, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = SetupPromptCli.Run(args, dir.Path, null, output, error);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public void It_prints_a_setup_prompt_with_the_repository_profile_and_steps()
    {
        using var dir = new TempDir();

        var (code, output, error) = Run(dir, "--profile", "profiles/friend.json");

        Assert.Equal(0, code);
        Assert.Equal("", error);
        Assert.Contains("# Set up chargehand for this repository", output);
        Assert.Contains($"`{Path.GetFullPath(dir.Path)}`", output);
        Assert.Contains($"`{Path.Combine(Path.GetFullPath(dir.Path), "profiles", "friend.json")}`", output);
        Assert.Contains("dotnet tool install --global Chargehand", output);
        Assert.Contains("chargehand --profile", output);
        Assert.Contains(" init .", output);
        Assert.Contains(" doctor", output);
        Assert.Contains(" run <<EOF", output);
        Assert.Contains("\"contract_version\": \"request/v1\"", output);
        Assert.Contains("claude mcp add chargehand", output);
        Assert.Contains("Do not print API keys, tokens or the contents of credential files.", output);
        Assert.Contains(" report`", output);
    }

    [Fact]
    public void Without_a_profile_it_uses_the_per_user_default()
    {
        using var dir = new TempDir();

        var (code, output, _) = Run(dir);

        Assert.Equal(0, code);
        Assert.Contains("chargehand/profile.json", output.Replace('\\', '/'));
    }

    [Fact]
    public void It_accepts_a_repository_path_and_resolves_it_absolutely()
    {
        using var dir = new TempDir();
        var repository = dir.Write("repo/README.md", "# repository\n");
        var repoPath = Path.GetDirectoryName(repository)!;

        var (code, output, _) = Run(dir, "repo", "--profile", "profile.json");

        Assert.Equal(0, code);
        Assert.Contains($"`{repoPath}`", output);
        Assert.Contains($"`{Path.Combine(dir.Path, "profile.json")}`", output);
    }

    [Theory]
    [InlineData("--unknown")]
    [InlineData("--profile")]
    [InlineData("one", "two")]
    public void A_bad_argument_is_a_usage_error(params string[] args)
    {
        using var dir = new TempDir();

        var (code, _, error) = Run(dir, args);

        Assert.Equal(2, code);
        Assert.Contains("usage: chargehand setup-prompt", error);
    }

    [Fact]
    public void A_path_that_is_not_a_directory_is_a_usage_error()
    {
        using var dir = new TempDir();

        var (code, _, error) = Run(dir, "missing");

        Assert.Equal(2, code);
        Assert.Contains("is not a directory", error);
    }

    [Fact]
    public void The_cli_prints_it_without_a_profile()
    {
        var (code, output, error) = CliEntryTests.Run(["setup-prompt"]);

        Assert.True(code == 0, $"exit {code}; stderr: {error}");
        Assert.Contains("# Set up chargehand for this repository", output);
        Assert.DoesNotContain("usage:", output + error);
    }
}
