using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Chargehand.Tests;

/// <summary>Issue 1205: a stranger's clean-install check runs <c>chargehand --version</c> and <c>chargehand doctor</c> against the built
/// CLI itself, so these start the CLI's own entry point as a process.</summary>
public sealed partial class CliEntryTests
{
    private const string FakeToken = "fake-token-6f2b1c0d9e8a7b5c4d3e2f1a0b9c8d7e";

    [GeneratedRegex(@"^chargehand [0-9]")]
    private static partial Regex VersionLine();

    private static string CliDll()
    {
        // The test project builds the CLI (a build-only project reference); both land under the same configuration and framework folders.
        var tfm = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var dll = Repo.Path("src", "Chargehand.Cli", "bin", tfm.Parent!.Name, tfm.Name, "Chargehand.Cli.dll");
        Assert.True(File.Exists(dll), $"the CLI was not built at {dll}");
        return dll;
    }

    internal static (int Code, string Out, string Err) Run(IEnumerable<string> args, IReadOnlyDictionary<string, string>? env = null)
    {
        using var home = new TempDir();
        var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = home.Path, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        psi.ArgumentList.Add(CliDll());
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        psi.Environment["HOME"] = home.Path;
        psi.Environment["USERPROFILE"] = home.Path;
        psi.Environment["XDG_CONFIG_HOME"] = Path.Combine(home.Path, "config");
        // No agent CLI is reachable whatever the machine has installed: doctor's runtime check then fails the same way everywhere.
        psi.Environment["PATH"] = home.Path;
        foreach (var name in new[] { "CHARGEHAND_PROFILE", "CHARGEHAND_RUNTIME", "CHARGEHAND_RUNNER_KEY" })
            psi.Environment.Remove(name);
        foreach (var (name, value) in env ?? new Dictionary<string, string>())
            psi.Environment[name] = value;
        using var process = Process.Start(psi)!;
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(120_000), "the CLI did not finish");
        return (process.ExitCode, stdout.Result, stderr.Result);
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("-v")]
    [InlineData("version")]
    public void The_version_flag_prints_the_tool_name_and_version_and_exits_zero(string flag)
    {
        var (code, output, error) = Run([flag]);

        Assert.True(code == 0, $"exit {code}; stderr: {error}");
        Assert.Matches(VersionLine(), output.Split('\n')[0]);
        Assert.DoesNotContain("usage:", output + error, StringComparison.Ordinal);
    }

    [Fact]
    public void The_version_flag_before_a_profile_option_also_answers()
    {
        var (code, output, _) = Run(["--profile", "nowhere.json", "--version"]);

        Assert.Equal(0, code);
        Assert.Matches(VersionLine(), output.Split('\n')[0]);
    }

    [Fact]
    public void Doctor_prints_a_report_with_its_sections_and_never_a_credential()
    {
        var env = new Dictionary<string, string>
        {
            ["ANTHROPIC_API_KEY"] = FakeToken,
            ["CLAUDE_CODE_OAUTH_TOKEN"] = FakeToken + "-oauth",
            ["GITHUB_TOKEN"] = "ghp_" + FakeToken,
            ["CHARGEHAND_REPORT_REDACT"] = "acmecorp, other-name",
        };

        var (code, output, error) = Run(["doctor", "--profile", "acmecorp-prod.json"], env);
        var all = output + error;

        Assert.Equal(1, code);
        foreach (var heading in new[] { "## Tool", "## Platform", "## Configuration", "## Checks" })
            Assert.Contains(heading + "\n", output.Replace("\r\n", "\n"), StringComparison.Ordinal);
        Assert.DoesNotContain(FakeToken, all, StringComparison.Ordinal);
        // The profile path is printed; a name CHARGEHAND_REPORT_REDACT lists is hidden in it, as in `chargehand report`.
        Assert.Contains("- profile ", output, StringComparison.Ordinal);
        Assert.DoesNotContain("acmecorp", all, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("- ANTHROPIC_API_KEY is set", output, StringComparison.Ordinal);
        Assert.Contains("fail", output, StringComparison.Ordinal);
    }
}
