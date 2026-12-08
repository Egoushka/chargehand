using System.Text.Json;


namespace Chargehand.Kernel.Tests;

/// <summary>The backstop before a push (ADR 0039): what a session's diff may not carry out to a remote. It is a pattern list, not a guarantee.</summary>
public abstract class DiffScanContract(DiffScanContract.IBackend backend)
{
    /// <summary>The two implementations of <see cref="DiffScan"/>: the C# one and the Rust library behind it (ADR 0108). Both answer to every test here.</summary>
    public interface IBackend
    {
        IReadOnlyList<ScanFinding> Scan(string diff, IReadOnlyList<string> literals, IReadOnlyList<string> paths);
        IReadOnlyList<string> ScanText(string text, IReadOnlyList<string> literals);
        (string Text, IReadOnlyList<string> Kinds) Redact(string text, IReadOnlyList<string> literals);
        IReadOnlyList<string> CiPaths(IReadOnlyList<string> paths);
    }

    private readonly IBackend DiffScan = backend;

    // Built at run time so this file holds no string a secret scanner would flag.
    private static readonly string AwsKey = "AKIA" + "IOSFODNN7EXAMPLE";
    private static readonly string PrivateKey = "-----BEGIN " + "RSA PRIVATE KEY-----";
    private static readonly string GithubToken = "gh" + "p_" + new string('a', 36);
    private static readonly string AnthropicKey = "sk-" + "ant-" + new string('b', 30);

    private static string Diff(params string[] added) =>
        "diff --git a/f.txt b/f.txt\n--- a/f.txt\n+++ b/f.txt\n@@ -0,0 +1 @@\n" + string.Join("", added.Select(l => $"+{l}\n"));

    [Fact]
    public void A_clean_diff_has_no_findings() =>
        Assert.Empty(DiffScan.Scan(Diff("var retries = 3;", "// retry twice"), ["not-in-the-diff-secret"], ["src/a.cs", "README.md"]));

    [Theory]
    [InlineData("aws")]
    [InlineData("private-key")]
    [InlineData("github-token")]
    [InlineData("anthropic-key")]
    public void Known_secret_shapes_in_added_lines_are_findings_named_without_their_value(string kind)
    {
        var line = kind switch { "aws" => AwsKey, "private-key" => PrivateKey, "github-token" => GithubToken, _ => AnthropicKey };
        var findings = DiffScan.Scan(Diff("var x = 1;", $"key = \"{line}\""), [], ["f.txt"]);
        var finding = Assert.Single(findings);
        Assert.Equal(kind, finding.Kind);
        Assert.DoesNotContain(line, finding.ToString());
        Assert.Equal("f.txt", finding.Path);
    }

    [Fact]
    public void Only_added_lines_count()
    {
        var removed = "diff --git a/f.txt b/f.txt\n--- a/f.txt\n+++ b/f.txt\n@@ -1 +0,0 @@\n-" + AwsKey + "\n";
        Assert.Empty(DiffScan.Scan(removed, [], ["f.txt"]));
        Assert.Empty(DiffScan.Scan("+++ b/f.txt\n context " + AwsKey + "\n", [], ["f.txt"]));
    }

    // An added line "++ x" reads "+++ x" in the diff; inside a hunk it is content, not a file header.
    [Theory]
    [InlineData("aws")]
    [InlineData("github-token")]
    public void An_added_line_that_begins_with_two_pluses_is_scanned(string kind)
    {
        var secret = kind == "aws" ? AwsKey : GithubToken;
        var finding = Assert.Single(DiffScan.Scan(Diff("++ " + secret), [], ["f.txt"]));
        Assert.Equal(kind, finding.Kind);
        Assert.Equal("f.txt", finding.Path);
    }

    [Fact]
    public void A_content_line_that_looks_like_a_file_header_does_not_change_the_path()
    {
        var diff = Diff("++ b/other.txt", "key = " + AwsKey);
        Assert.Equal("f.txt", Assert.Single(DiffScan.Scan(diff, [], ["f.txt"])).Path);
    }

    [Fact]
    public void Each_file_section_names_its_own_path_and_a_deleted_file_has_none()
    {
        var diff = "diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -0,0 +1 @@\n+" + AwsKey + "\n"
            + "diff --git a/gone.txt b/gone.txt\n--- a/gone.txt\n+++ /dev/null\n@@ -1 +0,0 @@\n-x\n"
            + "diff --git a/b.txt b/b.txt\n--- a/b.txt\n+++ b/b.txt\n@@ -0,0 +1 @@\n+" + GithubToken + "\n";
        var findings = DiffScan.Scan(diff, [], ["a.txt", "gone.txt", "b.txt"]);
        Assert.Contains(new ScanFinding("aws", "a.txt"), findings);
        Assert.Contains(new ScanFinding("github-token", "b.txt"), findings);
        Assert.Equal(2, findings.Count);
    }

    [Fact]
    public void A_credential_literal_is_a_finding_whatever_its_shape()
    {
        var findings = DiffScan.Scan(Diff("token = plain-secret-value-42"), ["plain-secret-value-42"], ["f.txt"]);
        Assert.Equal("credential-literal", Assert.Single(findings).Kind);
        Assert.Empty(DiffScan.Scan(Diff("token = short"), ["short"], ["f.txt"]));               // under 8 characters: too likely to match by accident
    }

    [Theory]
    [InlineData(".env", true)]
    [InlineData("config/.env.production", true)]
    [InlineData(".env.example", false)]
    [InlineData("deploy/id_rsa", true)]
    [InlineData("keys/server.pem", true)]
    [InlineData("certs/client.pfx", true)]
    [InlineData("src/environment.cs", false)]
    [InlineData("docs/keys.md", false)]
    public void A_secret_like_file_name_is_a_finding(string path, bool finding) =>
        Assert.Equal(finding, DiffScan.Scan("", [], [path]).Any(f => f.Kind == "secret-file"));

    [Theory]
    [InlineData(".github/workflows/ci.yml", true)]
    [InlineData(".github/actions/setup/action.yml", true)]
    [InlineData(".gitlab-ci.yml", true)]
    [InlineData("azure-pipelines.yml", true)]
    [InlineData(".circleci/config.yml", true)]
    [InlineData("Jenkinsfile", true)]
    [InlineData(".github/CODEOWNERS", false)]
    [InlineData("docs/ci.md", false)]
    public void A_change_to_ci_configuration_is_named_because_pushing_it_can_run_it(string path, bool ci) =>
        Assert.Equal(ci, DiffScan.CiPaths([path, "src/a.cs"]).Contains(path));

    // Redact looks for a literal's JSON-escaped form with JsonEncodedText (no reflection, for AOT); it must escape as the serializer does.
    [Theory]
    [InlineData("pa\"ss\\word<&>'+\u00e9\u2028\t\n")]
    [InlineData("plain-value-123")]
    public void A_literal_is_escaped_as_the_serializer_escapes_it(string literal) =>
        Assert.Equal(JsonSerializer.Serialize(literal)[1..^1], JsonEncodedText.Encode(literal).Value);

    [Theory]
    [InlineData("a {H}\nbody\n{F} tail", "a [redacted:private-key] tail")]
    [InlineData("{\"k\":\"{H}\\nbody\",\"z\":1}", "{\"k\":\"[redacted:private-key]\",\"z\":1}")]
    [InlineData("{H} body to the end", "[redacted:private-key]")]
    [InlineData("{H} body to the end\n", "[redacted:private-key]\n")]
    public void A_private_key_is_redacted_from_header_to_footer_quote_or_end(string template, string expected)
    {
        var text = template.Replace("{H}", PrivateKey).Replace("{F}", "-----END " + "RSA PRIVATE KEY-----");
        var (redacted, kinds) = DiffScan.Redact(text, []);
        Assert.Equal(expected, redacted);
        Assert.Equal(["private-key"], kinds);
    }

    [Fact]
    public void A_literal_is_redacted_in_its_plain_and_its_json_escaped_form()
    {
        var literal = "pa\"ss\\word<&>+\u00e9\u2028";
        var escaped = JsonEncodedText.Encode(literal).Value;
        var (text, kinds) = DiffScan.Redact($"plain {literal} escaped {escaped} {AwsKey}", [literal, "short"]);
        Assert.Equal("plain [redacted] escaped [redacted] [redacted:aws]", text);
        Assert.Equal(["aws", "credential-literal"], kinds);
    }

    [Fact]
    public void A_literal_of_eight_utf16_units_counts_though_it_has_four_characters()
    {
        var literal = string.Concat(Enumerable.Repeat("\U0001F600", 4));
        Assert.Equal(["credential-literal"], DiffScan.ScanText("x" + literal, [literal]));
    }
}

public sealed class ManagedBackend : DiffScanContract.IBackend
{
    public IReadOnlyList<ScanFinding> Scan(string diff, IReadOnlyList<string> literals, IReadOnlyList<string> paths) => Kernel.DiffScan.ScanManaged(diff, literals, paths);
    public IReadOnlyList<string> ScanText(string text, IReadOnlyList<string> literals) => Kernel.DiffScan.ScanTextManaged(text, literals);
    public (string Text, IReadOnlyList<string> Kinds) Redact(string text, IReadOnlyList<string> literals) => Kernel.DiffScan.RedactManaged(text, literals);
    public IReadOnlyList<string> CiPaths(IReadOnlyList<string> paths) => Kernel.DiffScan.CiPathsManaged(paths);
}

/// <summary>Fails, not skips, when the library is missing: a green run must mean the Rust build was checked (cargo builds it with the Kernel project).</summary>
public sealed class NativeBackend : DiffScanContract.IBackend
{
    public NativeBackend() => Assert.True(DiffScanNative.IsAvailable, "libchargehand_diffscan.so did not load: run `cargo build --release` in native/diffscan");

    public IReadOnlyList<ScanFinding> Scan(string diff, IReadOnlyList<string> literals, IReadOnlyList<string> paths) => DiffScanNative.Scan(diff, literals, paths)!;
    public IReadOnlyList<string> ScanText(string text, IReadOnlyList<string> literals) => DiffScanNative.ScanText(text, literals)!;
    public (string Text, IReadOnlyList<string> Kinds) Redact(string text, IReadOnlyList<string> literals) => DiffScanNative.Redact(text, literals)!.Value;
    public IReadOnlyList<string> CiPaths(IReadOnlyList<string> paths) => DiffScanNative.CiPaths(paths)!;
}

public class DiffScanManagedTests() : DiffScanContract(new ManagedBackend());

public class DiffScanNativeTests() : DiffScanContract(new NativeBackend());
