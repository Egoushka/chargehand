using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Chargehand.Automation;
using Chargehand.Modules.Intake.Api;
using Chargehand.TestEnvironment;

namespace Chargehand.Tests;

/// <summary>#2372: an ordinary GitHub https checkout is fetched with the App's installation token as an HTTP header in the environment of that one git process,
/// and a checkout whose origin is not GitHub https keeps its own credentials.</summary>
public sealed class GitRepositoryHeadsAuthTests
{
    private const string Token = "ghs_secrettoken";

    private static readonly string ExpectedAuthorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("x-access-token:" + Token));

    [Theory]
    [InlineData("https://github.com/octo/repo.git", "https://github.com/")]
    [InlineData("https://github.example.test/octo/repo.git", "https://github.example.test/")]
    public async Task An_ordinary_GitHub_https_checkout_sends_the_installation_token_only_in_that_fetches_environment(string originUrl, string prefix)
    {
        var pair = CheckoutOfLocal();
        using var origin = pair.Origin;
        using var checkout = pair.Checkout;
        var stale = Git(checkout.Path, "rev-parse", "origin/HEAD");
        Git(checkout.Path, "remote", "set-url", "origin", originUrl);
        Commit(origin, "two");

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Git(checkout.Path, "config", $"url.http://127.0.0.1:{port}/.insteadOf", prefix);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var request = CaptureRequestAsync(listener, timeout.Token);

        List<(string Owner, string Repository)> asked = [];
        var clones = new ManagedClones(Path.Combine(checkout.Path, "clones"), (owner, repository, _) =>
        {
            asked.Add((owner, repository));
            return Task.FromResult(Token);
        });
        List<string> warnings = [];
        var commit = await new GitRepositoryHeads(warnings.Add, clones).CurrentCommitAsync(checkout.Path, timeout.Token);
        var head = await request.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal([("octo", "repo")], asked);
        Assert.Equal(stale, commit);
        Assert.Contains($"Authorization: {ExpectedAuthorization}", head, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Token, head, StringComparison.Ordinal);
        Assert.Contains(warnings, w => w.Contains("could not fetch", StringComparison.Ordinal));
        Assert.DoesNotContain(Token, string.Join("\n", warnings), StringComparison.Ordinal);
        Assert.DoesNotContain(ExpectedAuthorization, string.Join("\n", warnings), StringComparison.Ordinal);
        var config = File.ReadAllText(Path.Combine(checkout.Path, ".git", "config"));
        Assert.DoesNotContain(Token, config, StringComparison.Ordinal);
        Assert.DoesNotContain(ExpectedAuthorization, config, StringComparison.Ordinal);
        Assert.DoesNotContain("extraHeader", config, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(originUrl, config, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("local")]
    [InlineData("ssh")]
    [InlineData("gitlab.com")]
    [InlineData("gitlab.example.test")]
    public async Task An_ordinary_checkout_whose_origin_is_not_GitHub_https_is_not_sent_the_installation_token(string kind)
    {
        var pair = CheckoutOfLocal();
        using var origin = pair.Origin;
        using var checkout = pair.Checkout;
        Commit(origin, "two");
        var fresh = Git(origin.Path, "rev-parse", "HEAD");
        var mapped = "file://" + origin.Path;
        switch (kind)
        {
            case "ssh":
                Git(checkout.Path, "remote", "set-url", "origin", "git@github.com:octo/repo.git");
                Git(checkout.Path, "config", $"url.{mapped}.insteadOf", "git@github.com:octo/repo.git");
                break;
            case "gitlab.com":
                Git(checkout.Path, "remote", "set-url", "origin", "https://gitlab.com/octo/repo.git");
                Git(checkout.Path, "config", $"url.{mapped}.insteadOf", "https://gitlab.com/octo/repo.git");
                break;
            case "gitlab.example.test":
                Git(checkout.Path, "remote", "set-url", "origin", "https://gitlab.example.test/group/sub/repo.git");
                Git(checkout.Path, "config", $"url.{mapped}.insteadOf", "https://gitlab.example.test/group/sub/repo.git");
                break;
        }
        var asked = 0;
        var clones = new ManagedClones(Path.Combine(checkout.Path, "clones"), (_, _, _) =>
        {
            asked++;
            return Task.FromResult(Token);
        });
        List<string> warnings = [];

        var commit = await new GitRepositoryHeads(warnings.Add, clones).CurrentCommitAsync(checkout.Path, default);

        Assert.Equal(fresh, commit);
        Assert.Equal(0, asked);
        Assert.Empty(warnings);
    }

    [Fact]
    public async Task Managed_clones_authenticate_an_explicit_owner_and_repository_and_wrap_an_app_failure()
    {
        using var dir = new TempDir();
        List<(string Owner, string Repository)> asked = [];
        var clones = new ManagedClones(Path.Combine(dir.Path, "repos"), (owner, repository, _) =>
        {
            asked.Add((owner, repository));
            return Task.FromResult(Token);
        });

        var env = await clones.AuthAsync("octo", "other", default);

        Assert.Equal([("octo", "other")], asked);
        Assert.Equal("1", env["GIT_CONFIG_COUNT"]);
        Assert.Equal("http.extraHeader", env["GIT_CONFIG_KEY_0"]);
        Assert.Equal($"Authorization: {ExpectedAuthorization}", env["GIT_CONFIG_VALUE_0"]);
        Assert.DoesNotContain(Token, env["GIT_CONFIG_VALUE_0"], StringComparison.Ordinal);

        var failing = new ManagedClones(Path.Combine(dir.Path, "repos"), (_, _, _) => Task.FromException<string>(new Chargehand.Modules.Forge.Api.GitHubAppException("the app is not installed")));
        var e = await Assert.ThrowsAsync<IntakeException>(() => failing.AuthAsync("octo", "other", default));
        Assert.Equal("the app is not installed", e.Message);
    }

    private static (TempDir Origin, TempDir Checkout) CheckoutOfLocal()
    {
        var origin = new TempDir();
        var checkout = new TempDir();
        GitTemplate.Init(origin.Path);
        File.WriteAllText(Path.Combine(origin.Path, "a.txt"), "one");
        Git(origin.Path, "add", ".");
        Git(origin.Path, "-c", "user.name=t", "-c", "user.email=t@example.test", "commit", "-q", "-m", "one");
        Git(checkout.Path, "clone", "-q", origin.Path, ".");
        Git(checkout.Path, "config", "credential.helper", "");
        return (origin, checkout);
    }

    private static void Commit(TempDir origin, string message) =>
        Git(origin.Path, "-c", "user.name=t", "-c", "user.email=t@example.test", "commit", "-q", "--allow-empty", "-m", message);

    private static async Task<string> CaptureRequestAsync(TcpListener listener, CancellationToken ct)
    {
        using var client = await listener.AcceptTcpClientAsync(ct);
        listener.Stop();
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
        var head = new StringBuilder();
        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrEmpty(line))
                break;
            head.AppendLine(line);
        }
        await stream.WriteAsync("HTTP/1.1 401 Unauthorized\r\nWWW-Authenticate: Basic realm=\"test\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), ct);
        await stream.FlushAsync(ct);
        return head.ToString();
    }

    private static string Git(string directory, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', args)}: {process.StandardError.ReadToEnd()}");
        return output.Trim();
    }
}
