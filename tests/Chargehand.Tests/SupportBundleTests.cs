using Chargehand.Onboarding;

namespace Chargehand.Tests;

/// <summary>chargehand report: a bundle meant for a public issue holds no secret-shaped value, home path, host or request text.</summary>
public class SupportBundleTests
{
    private const string Home = "/home/jdoe";
    private static readonly RedactionContext Context = new(Home, "jdoe", "jdoe-laptop", ["Acme"]);

    // Built at run time so the test file itself holds nothing a secret scanner would flag.
    private static readonly string[] Secrets =
    [
        "sk-" + "ant-api03-" + new string('Q', 40),
        "ghp_" + new string('a', 36),
        "github_pat_" + new string('B', 30),
        "xoxb-" + "1234567890-abcdefghij",
        "AKIA" + "ABCDEFGHIJKLMNOP",
        "eyJhbGciOiJIUzI1NiJ9." + "eyJzdWIiOiIxMjM0NTY3ODkwIn0." + "c2lnbmF0dXJl",
        "1f".PadRight(64, 'a') + "9",
        "Zm9vYmFyYmF6cXV4MTIzNDU2Nzg5MGFiY2RlZmdoaWo=",
    ];

    private sealed class FakeHost(Dictionary<string, string> files) : IReportHost
    {
        public string ToolVersion => "9.9.9";
        public string Os => "Linux 6.1";
        public string Architecture => "X64";
        public string DotnetVersion => ".NET 10.0.0";
        public RedactionContext Redaction => Context;
        public Task<string?> BinaryVersionAsync(string binary, CancellationToken ct) => Task.FromResult<string?>(binary == "git" ? $"git version 2.45 at {Home}/bin/git" : null);
        public string? EnvironmentVariable(string name) => name == "ANTHROPIC_API_KEY" ? Secrets[0] : null;
        public string? ReadFile(string path) => files.GetValueOrDefault(path);
    }

    private static string Profile() => $$"""
        {
          "schema": "profile/v1",
          "worker_root": "{{Home}}/work/acme-billing",
          "secrets": [{ "env": true }, { "command": ["op", "read", "op://Private/{item}/password"] }],
          "opencode": { "url": "https://opencode.internal.acme.example:4096", "password_secret": "acme-opencode-password", "version": "2.0.18" },
          "http": { "port": 4300, "api_key_secret": "acme-chargehand-key", "accounts": [{ "name": "acme-peer", "max_usd_per_month": 20 }] },
          "telemetry": { "otlp_endpoint": "https://langfuse.acme.example/api/public/otel", "public_key_secret": "acme-langfuse-public", "secret_key_secret": "x", "note": "{{Secrets[1]}}" },
          "mcp_servers": { "acme-memory": { "url": "https://10.20.30.40:8443/mcp", "headers": { "Authorization": "Bearer {{Secrets[5]}}" } } },
          "memory": [{ "name": "acme-notes", "server": "acme-memory", "namespace": "acme" }],
          "models": { "provider/worker-model": "anthropic/sonnet" },
          "contact": "jdoe@acme.example"
        }
        """;

    private static string RunLog() =>
        """{"run_id":"run-1","type":"start","started":"2026-12-08T00:00:00Z","request":{"text":"Why does Acme billing fail for jdoe?","context":{"preset":"cheap","repository":{"path":"/home/jdoe/work/acme-billing","commit":"893fa137d90ec0c67f6f9b43490d4275577517bb"}}}}""" + "\n" +
        """{"run_id":"run-1","type":"call","node_id":"worker","kind":"worker","model":"anthropic/sonnet","latency_ms":1200,"tokens":{"input":2,"output":16},"prompt_chain":{"as_sent":{"prompt":"SECRET PROMPT TEXT"}}}""" + "\n" +
        """{"run_id":"run-1","type":"run","finished":"2026-12-08T00:00:09Z","result":{"status":"failed","summary":"the code of acme-billing says X","error":{"code":"runtime_unavailable","message":"cannot reach https://opencode.internal.acme.example:4096 as jdoe","retryable":true}}}""";

    private static async Task<string> BuildAsync()
    {
        var host = new FakeHost(new() { ["p.json"] = Profile(), ["log.jsonl"] = RunLog() });
        var doctor = new List<CheckResult> { new(CheckStatus.Fail, "runtime", $"no agent CLI under {Home}/.local/bin", $"install it for {Secrets[2]}"), new(CheckStatus.Fail, "secret acme-opencode-password", "does not resolve", "set it") };
        return await SupportBundle.BuildAsync("p.json", "log.jsonl", doctor, host, Context, CancellationToken.None);
    }

    [Fact]
    public async Task No_secret_shaped_value_survives_in_the_bundle()
    {
        var bundle = await BuildAsync();

        foreach (var secret in Secrets)
            Assert.DoesNotContain(secret, bundle);
    }

    [Fact]
    public async Task No_home_path_user_host_ip_or_private_name_survives()
    {
        var bundle = await BuildAsync();

        foreach (var private_ in new[] { Home, "jdoe", "jdoe-laptop", "Acme", "acme", "10.20.30.40", "internal.acme.example", "langfuse", "op://Private", "opencode-password" })
            Assert.DoesNotContain(private_, bundle, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_request_the_prompts_and_the_answer_never_enter_the_bundle()
    {
        var bundle = await BuildAsync();

        Assert.DoesNotContain("billing fail", bundle);
        Assert.DoesNotContain("SECRET PROMPT TEXT", bundle);
        Assert.DoesNotContain("code of", bundle);
    }

    [Fact]
    public async Task What_a_maintainer_needs_to_debug_stays()
    {
        var bundle = await BuildAsync();

        Assert.Contains("chargehand 9.9.9", bundle);
        Assert.Contains("Linux 6.1 X64", bundle);
        Assert.Contains("git git version 2.45", bundle);
        Assert.Contains("ANTHROPIC_API_KEY is set", bundle);
        Assert.Contains("fail runtime: no agent CLI under ~/.local/bin", bundle);
        Assert.Contains("\"worker_root\": \"~/work/", bundle);
        Assert.Contains("\"provider/worker-model\": \"anthropic/sonnet\"", bundle);
        Assert.Contains("\"code\": \"runtime_unavailable\"", bundle);
        Assert.Contains("\"latency_ms\": 1200", bundle);
    }

    [Fact]
    public void A_commit_id_stays_and_a_long_random_token_goes()
    {
        var sha = "893fa137d90ec0c67f6f9b43490d4275577517bb";

        Assert.Equal($"at {sha}", BundleRedactor.Text($"at {sha}", Context));
        Assert.Equal("at <token>", BundleRedactor.Text("at " + Secrets[7], Context));
    }

    [Theory]
    [InlineData("C:\\Users\\jdoe\\work\\app", "<path>")]
    [InlineData("/Users/someone/app/file.cs", "~/app/file.cs")]
    [InlineData("write to /srv/private-project/out", "write to <path>")]
    [InlineData("see /usr/bin/git", "see /usr/bin/git")]
    [InlineData("user me@example.org", "user <email>")]
    [InlineData("https://user:pw@git.example.org/a/b?token=1", "https://<host>")]
    [InlineData("http://127.0.0.1:4096/v1/x", "http://127.0.0.1:4096")]
    public void Each_shape_is_replaced(string input, string expected) =>
        Assert.Equal(expected, BundleRedactor.Text(input, Context));

    [Fact]
    public void A_profile_that_is_not_json_is_reported_without_its_text() =>
        Assert.StartsWith("the profile is not valid JSON", SupportBundle.ProfileText("{ \"a\": sk-nope "));

    [Fact]
    public void Without_a_profile_or_a_log_the_bundle_says_so()
    {
        Assert.Equal("no profile file; defaults apply", SupportBundle.ProfileText(null));
        Assert.Equal("no run log yet", SupportBundle.LastRun(null));
    }
}
