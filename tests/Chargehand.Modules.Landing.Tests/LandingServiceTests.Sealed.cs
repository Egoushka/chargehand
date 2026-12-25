using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Tests;

public sealed partial class LandingServiceTests
{
    // Made up throughout: the shape of a file sops seals in dotenv form for an age recipient, with nothing real in it.
    private const string Cipher = "ENC[AES256_GCM,data:bWFkZXVw,iv:bWFkZXVwaXY=,tag:bWFkZXVwdGFn,type:str]";
    private const string Recipient = "sops_age__list_0__map_recipient=age1madeup00000000000000000000000000000000000000000000000000000\n";
    private const string Wrapped = "sops_age__list_0__map_enc=-----BEGIN AGE ENCRYPTED FILE-----\\nbWFkZXVw\\n-----END AGE ENCRYPTED FILE-----\\n\n";
    private const string Mac = "sops_mac=" + Cipher + "\n";
    private const string Tail = "sops_lastmodified=2020-01-01T00:00:00Z\nsops_unencrypted_suffix=_unencrypted\nsops_version=3.9.0\n";
    private const string Values = "#ENC[AES256_GCM,data:bWFkZXVw,iv:bWFkZXVwaXY=,tag:bWFkZXVwdGFn,type:comment]\nMADE_UP=" + Cipher + "\nEMPTY=\n";
    private const string Sealed = Values + Wrapped + Recipient + Mac + Tail;
    private const string Plain = "made-up-plain-value";

    [Fact]
    public async Task A_changed_env_file_that_sops_sealed_whole_lands()
    {
        var result = await _svc.SubmitAsync(Change("sealed", ("stacks/x/.env.enc", Sealed))).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal((LandOutcome.Landed, ""), (result.Outcome, result.Detail));
    }

    public static TheoryData<string, string> NotSealed => new()
    {
        { "left plain by the suffix rule", Sealed.Replace("EMPTY=", "KEPT_unencrypted=" + Plain, StringComparison.Ordinal) },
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
