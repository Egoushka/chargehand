using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Tests;

public sealed partial class LandingServiceTests
{
    // Made up throughout: the shape of a file sops seals in dotenv form for an age recipient, with nothing real in it.
    private const string Data = "bWFkZXVw";
    private const string Iv = "bWFkZS11cC1pdi1tYWRlLXVwLWl2LW1hZGUtdXAtaXY=";      // 32 bytes, the nonce sops uses
    private const string Tag = "bWFkZS11cC10YWctMDAwMA==";                          // 16 bytes
    private const string Cipher = "ENC[AES256_GCM,data:" + Data + ",iv:" + Iv + ",tag:" + Tag + ",type:str]";
    private const string Recipient = "sops_age__list_0__map_recipient=age1madeup0000000000000000000000000000000000000000000000000000\n";
    private const string Mac = "sops_mac=" + Cipher + "\n";
    private const string Tail = "sops_lastmodified=2020-01-01T00:00:00Z\nsops_unencrypted_suffix=_unencrypted\nsops_version=3.9.0\n";
    private const string Comment = "#ENC[AES256_GCM,data:" + Data + ",iv:" + Iv + ",tag:" + Tag + ",type:comment]\n";
    private const string Values = Comment + "MADE_UP=" + Cipher + "\nEMPTY_VALUE=\n";
    private const string Plain = "made-up-plain-value";

    // The age header one X25519 recipient gets, and the 64 bytes that hold the sealed 32-byte data key.
    private static readonly string Header = "age-encryption.org/v1\n-> X25519 " + new string('A', 43) + "\n" + new string('B', 43) + "\n--- " + new string('C', 43) + "\n";
    private static readonly string Wrapped = Armor(Header + new string('k', 64));
    private static readonly string Sealed = Values + Wrapped + Recipient + Mac + Tail;

    // The same for an age-plugin-se recipient, beside the X25519 one: a 4-byte key tag, a 33-byte compressed P-256 share, the 32-byte wrapped file key.
    private const string SeRecipient = "sops_age__list_1__map_recipient=age1se1qqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqq\n";
    private static readonly string SeWrapped = SeKey("piv-p256", 6, 44, 43);
    private static readonly string Mixed = Values + Wrapped + Recipient + SeWrapped + SeRecipient + Mac + Tail;

    private static string SeKey(string type, int tag, int share, int body) => Armor("age-encryption.org/v1\n-> " + type + " " + new string('D', tag) + " "
        + new string('E', share) + "\n" + new string('F', body) + "\n--- " + new string('G', 43) + "\n" + new string('k', 64), 1);

    private static string Armor(string body, int index = 0) => $"sops_age__list_{index}__map_enc=-----BEGIN AGE ENCRYPTED FILE-----\\n"
        + string.Concat(Convert.ToBase64String(System.Text.Encoding.Latin1.GetBytes(body)).Chunk(64).Select(line => new string(line) + "\\n"))
        + "-----END AGE ENCRYPTED FILE-----\\n\n";

    [Fact]
    public async Task A_changed_env_file_that_sops_sealed_whole_lands()
    {
        var result = await _svc.SubmitAsync(Change("sealed", ("stacks/x/.env.enc", Sealed))).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal((LandOutcome.Landed, ""), (result.Outcome, result.Detail));
    }

    [Fact]
    public async Task A_changed_env_file_sealed_for_an_x25519_and_a_secure_enclave_recipient_lands()
    {
        var result = await _svc.SubmitAsync(Change("mixed", ("stacks/x/.env.enc", Mixed))).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal((LandOutcome.Landed, ""), (result.Outcome, result.Detail));
    }

    public static TheoryData<string, string> NotSealed => new()
    {
        { "left plain by the suffix rule", Sealed.Replace("EMPTY_VALUE=", "KEPT_unencrypted=" + Plain, StringComparison.Ordinal) },
        { "a recipient that is not an age key", Sealed.Replace(Recipient, "sops_age__list_0__map_recipient=age1madeupplainvalue\n", StringComparison.Ordinal) },
        { "an uppercase string read as an empty value", Sealed + "MADEUPSECRET234567=\n" },
        { "data that is not whole base64", Sealed.Replace("MADE_UP=ENC[AES256_GCM,data:" + Data, "MADE_UP=ENC[AES256_GCM,data:madeupplain", StringComparison.Ordinal) },
        { "a short iv", Sealed.Replace("MADE_UP=ENC[AES256_GCM,data:" + Data + ",iv:" + Iv, "MADE_UP=ENC[AES256_GCM,data:" + Data + ",iv:" + Data, StringComparison.Ordinal) },
        { "a short tag", Sealed.Replace("MADE_UP=" + Cipher, "MADE_UP=" + Cipher.Replace(Tag, Data, StringComparison.Ordinal), StringComparison.Ordinal) },
        { "plain text in a wrapped key body", Sealed.Replace(Wrapped, Armor(Plain), StringComparison.Ordinal) },
        { "plain text after the sealed key", Sealed.Replace(Wrapped, Armor(Header + new string('k', 64) + Plain), StringComparison.Ordinal) },
        { "another suffix", Sealed.Replace("suffix=_unencrypted", "suffix=_madeupplainvalue", StringComparison.Ordinal) },
        { "a plain value", Sealed.Replace("MADE_UP=" + Cipher, "MADE_UP=" + Plain, StringComparison.Ordinal) },
        { "text after the ciphertext", Sealed.Replace("MADE_UP=" + Cipher, "MADE_UP=" + Cipher + Plain, StringComparison.Ordinal) },
        { "a plain comment", "# " + Plain + "\n" + Sealed },
        { "a plain value named like metadata", Sealed + "sops_note=" + Plain + "\n" },
        { "a plain mac", Sealed.Replace(Mac, "sops_mac=" + Plain + "\n", StringComparison.Ordinal) },
        { "no mac", Sealed.Replace(Mac, "", StringComparison.Ordinal) },
        { "no key to open it", Sealed.Replace(Wrapped, "", StringComparison.Ordinal) },
        { "the sops block deleted", Values },
        { "a line that does not parse", Sealed + Plain + "\n" },
        { "another format", "{\"data\": \"" + Cipher + "\", \"sops\": {\"mac\": \"" + Cipher + "\"}}\n" },
        { "an empty value under a name that is not a variable name", Sealed + Plain + "=\n" },
        { "empty", "" },
        { "a plain value beside secure enclave recipients", Mixed.Replace("MADE_UP=" + Cipher, "MADE_UP=" + Plain, StringComparison.Ordinal) },
        { "an unknown stanza type", Mixed.Replace(SeWrapped, SeKey("p256tag", 6, 44, 43), StringComparison.Ordinal) },
        { "a stanza type that only starts like a known one", Mixed.Replace(SeWrapped, SeKey("piv-p256v2", 6, 44, 43), StringComparison.Ordinal) },
        { "a short piv-p256 tag", Mixed.Replace(SeWrapped, SeKey("piv-p256", 5, 44, 43), StringComparison.Ordinal) },
        { "a long piv-p256 tag", Mixed.Replace(SeWrapped, SeKey("piv-p256", 7, 44, 43), StringComparison.Ordinal) },
        { "a short piv-p256 key", Mixed.Replace(SeWrapped, SeKey("piv-p256", 6, 43, 43), StringComparison.Ordinal) },
        { "a long piv-p256 key", Mixed.Replace(SeWrapped, SeKey("piv-p256", 6, 45, 43), StringComparison.Ordinal) },
        { "a short piv-p256 body", Mixed.Replace(SeWrapped, SeKey("piv-p256", 6, 44, 42), StringComparison.Ordinal) },
        { "a long piv-p256 body", Mixed.Replace(SeWrapped, SeKey("piv-p256", 6, 44, 44), StringComparison.Ordinal) },
        { "a short secure enclave recipient", Mixed.Replace(SeRecipient, SeRecipient.Replace("se1q", "se1", StringComparison.Ordinal), StringComparison.Ordinal) },
        { "a long secure enclave recipient", Mixed.Replace(SeRecipient, SeRecipient.Replace("se1q", "se1qq", StringComparison.Ordinal), StringComparison.Ordinal) },
        { "a secure enclave recipient outside bech32", Mixed.Replace(SeRecipient, SeRecipient.Replace("se1q", "se1b", StringComparison.Ordinal), StringComparison.Ordinal) },
        { "another plugin's recipient", Mixed.Replace("age1se1q", "age1yk1q", StringComparison.Ordinal) },
    };

    [Theory]
    [MemberData(nameof(NotSealed))]
    public async Task A_changed_env_file_that_is_not_sealed_whole_stays_refused_and_no_value_is_printed(string why, string content)
    {
        var result = await _svc.SubmitAsync(Change("unsealed", ("stacks/x/.env.enc", content), ("other.txt", "x\n"))).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.True(result.Reason == "scan", why + ": " + result.Reason);
        Assert.Equal(["stacks/x/.env.enc"], result.Files);
        Assert.Equal("found: secret-file", result.Detail);
        Assert.All(_svc.Ledger.Rows(), row => Assert.DoesNotContain(row.Values.SelectMany(v => v), v => v.Contains(Plain, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("aws", "data:AKIA" + "IOSFODNN7EXAMPLE")]
    [InlineData("private-term", "data:madeupemployer00")]
    public async Task The_other_scans_still_read_a_file_that_is_sealed_whole(string kind, string data)
    {
        _svc = NewService(new GitMirror(), ["madeupemployer"]);
        var content = Sealed.Replace("MADE_UP=ENC[AES256_GCM,data:" + Data, "MADE_UP=ENC[AES256_GCM," + data, StringComparison.Ordinal);

        var result = await _svc.SubmitAsync(Change("other", ("stacks/x/.env.enc", content))).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(("scan", "found: " + kind), (result.Reason, result.Detail));
    }

    [Fact]
    public async Task Removing_an_env_file_and_sealing_any_other_env_name_stay_refused()
    {
        var plain = await _svc.SubmitAsync(Change("name", ("stacks/x/.env", Sealed))).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(("scan", "found: secret-file"), (plain.Reason, plain.Detail));

        Assert.Equal(LandOutcome.Landed, (await _svc.SubmitAsync(Change("adds", ("stacks/x/.env.enc", Sealed))).WaitAsync(TimeSpan.FromSeconds(60))).Outcome);
        var removal = Removal("removes", "stacks/x/.env.enc");
        var removed = await _svc.SubmitAsync(removal).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(("scan", "found: secret-file"), (removed.Reason, removed.Detail));
    }

    private LandSubmission Removal(string id, string file)
    {
        var wt = Clone();
        Git(wt, "rm", "-q", file);
        Git(wt, "commit", "-q", "-m", "change " + id);
        Git(wt, "push", "-q", _svc.DirOf(Repo), $"HEAD:refs/landing/{id}");
        return new LandSubmission(Repo, id, Git(wt, "rev-parse", "HEAD"), [Unit]);
    }
}
