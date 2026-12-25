using System.Globalization;
using System.Text;
using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;
using Chargehand.Modules.Landing.Engine;
using Chargehand.Tests;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>S3 merge by lookup in the landing service: a merged tree whose affected pure units all have signed passing records skips its checks
/// with zero test runs and records a proof-lookup stage; every uncertain or negative case keeps the existing CheckSet behaviour.</summary>
public sealed partial class LandingProofLookupTests : IDisposable
{
    private const string Repo = "owner/app";
    private static readonly LandingCheck Unit = new("unit", "run-tests");

    private const string Rules = """
        [proof]
        gate = true

        [[unit]]
        id = "a-unit"
        run = "bash tests/check-a.sh"
        file = "tests/check-a.sh"
        covers = ["a.txt"]

        [[unit]]
        id = "b-unit"
        run = "bash tests/check-b.sh"
        file = "tests/check-b.sh"
        covers = ["b.txt"]

        [[unit]]
        id = "c-unit"
        run = "bash tests/check-c.sh"
        file = "tests/check-c.sh"
        covers = ["c.txt"]
        pure = false
        """;

    private const string CheckA = "#!/bin/sh\necho a\n";
    private const string CheckB = "#!/bin/sh\necho b\n";
    private const string CheckC = "#!/bin/sh\necho c\n";

    private readonly TempDir _dir = new();
    private readonly string _remote;
    private readonly ScriptedRunner _runner = new();
    private readonly FakeProofRecords _proof = new();
    private readonly LandingService _svc;
    private int _agents;

    public LandingProofLookupTests()
    {
        _remote = Path.Combine(_dir.Path, "remote.git");
        Git(_dir.Path, "init", "-q", "--bare", "-b", "main", _remote);
        var seed = Clone();
        Write(seed, "a.txt", "one\ntwo\n");
        Write(seed, "b.txt", "alpha\n");
        Write(seed, "c.txt", "cee\n");
        Write(seed, "tests/units.toml", Rules);
        Write(seed, "tests/check-a.sh", CheckA);
        Write(seed, "tests/check-b.sh", CheckB);
        Write(seed, "tests/check-c.sh", CheckC);
        Git(seed, "add", "-A");
        Git(seed, "commit", "-q", "-m", "base");
        Git(seed, "push", "-q", "origin", "HEAD:refs/heads/main");
        _svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), _runner,
            null, null, null, _proof);
        _svc.InitRepoAsync(Repo, _remote).GetAwaiter().GetResult();
    }

    public void Dispose() => _dir.Dispose();

    private static readonly Dictionary<string, string> Identity = new()
    {
        ["GIT_AUTHOR_NAME"] = "agent",
        ["GIT_AUTHOR_EMAIL"] = "agent@example.invalid",
        ["GIT_COMMITTER_NAME"] = "agent",
        ["GIT_COMMITTER_EMAIL"] = "agent@example.invalid",
    };

    private static string Git(string dir, params string[] args)
    {
        var r = GitRunner.RunAsync(dir, args, CancellationToken.None, environment: Identity).GetAwaiter().GetResult();
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', args)}: {r.Stderr}");
        return r.Stdout.Trim();
    }

    private static void Write(string wt, string file, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(wt, file))!);
        File.WriteAllText(Path.Combine(wt, file), content);
    }

    private string Clone()
    {
        var path = Path.Combine(_dir.Path, "agent-" + _agents++);
        Git(_dir.Path, "clone", "-q", _remote, path);
        return path;
    }

    private void PushRemote(Action<string> apply)
    {
        var wt = Clone();
        apply(wt);
        Git(wt, "add", "-A");
        Git(wt, "commit", "-q", "-m", "update main");
        Git(wt, "push", "-q", "origin", "HEAD:refs/heads/main");
    }

    private LandSubmission Change(string id, params (string File, string Content)[] files)
    {
        var wt = Clone();
        foreach (var (file, content) in files)
            Write(wt, file, content);
        Git(wt, "add", "-A");
        Git(wt, "commit", "-q", "-m", "change " + id);
        Git(wt, "push", "-q", _svc.DirOf(Repo), $"HEAD:refs/landing/{id}");
        return new LandSubmission(Repo, id, Git(wt, "rev-parse", "HEAD"), [Unit]);
    }

    private IReadOnlyList<Dictionary<string, string[]>> ProofStages(string id) =>
        [.. _svc.Ledger.Rows("stage", id).Where(r => r["what"][0] == "proof-lookup")];

    private static string BlobSha(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
#pragma warning disable CA5350 // git blob ids are defined as SHA1.
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData([.. Encoding.UTF8.GetBytes($"blob {data.Length}\0"), .. data]));
#pragma warning restore CA5350
    }

    private static string ExpectedKey(string id, string run, string image, string env, params (string Path, string Content)[] files)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"tcache/2\nunit:{id}\nrun:{Encoding.UTF8.GetByteCount(run)}:{run}\ngit:0\nimage:{image}\nenv:{env}\n");
        foreach (var (path, content) in files.OrderBy(f => f.Path, StringComparer.Ordinal))
            sb.Append(CultureInfo.InvariantCulture, $"file:{path}\0{BlobSha(content)}\0-\n");
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    [Fact]
    public async Task Passing_records_for_the_affected_pure_units_skip_checks_with_zero_runs_and_a_ledger_stage()
    {
        var result = await _svc.SubmitAsync(Change("p1", ("a.txt", "ONE\ntwo\n")));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(0, result.TestRuns);
        Assert.Equal(0, _runner.Calls);
        Assert.Equal(1, _proof.ImageCalls);
        Assert.Equal(1, _proof.LookupCalls);
        Assert.Equal([Repo], _proof.Repos);
        Assert.Equal([_proof.Image.PublicKey], _proof.PublicKeys);
        var expected = ExpectedKey("a-unit", "bash tests/check-a.sh", _proof.Image.Image, _proof.Image.Env,
            ("a.txt", "ONE\ntwo\n"), ("tests/check-a.sh", CheckA), ("tests/units.toml", Rules));
        Assert.Equal([expected], _proof.Keys);
        var stage = Assert.Single(ProofStages("p1"));
        Assert.Contains("skipped checks", stage["detail"][0]);
        Assert.Contains("a-unit", stage["detail"][0]);
        Assert.DoesNotContain("b-unit", stage["detail"][0]);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("red")]
    [InlineData("quarantined")]
    public async Task Missing_red_or_quarantined_records_fall_back_to_the_existing_checks(string mode)
    {
        _proof.Result = mode switch
        {
            "red" => ProofRecord.Red,
            "quarantined" => ProofRecord.Quarantined,
            _ => ProofRecord.Missing,
        };

        var result = await _svc.SubmitAsync(Change("f-" + mode, ("a.txt", "ONE\ntwo\n")));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(1, result.TestRuns);
        Assert.Equal(1, _runner.Calls);
        Assert.Equal(1, _proof.LookupCalls);
        var stage = Assert.Single(ProofStages("f-" + mode));
        Assert.StartsWith("fallback:", stage["detail"][0]);
        Assert.Contains(mode == "quarantined" ? "quarantined" : mode == "red" ? "red proof record" : "no valid signed passing proof record", stage["detail"][0]);
    }

    [Theory]
    [InlineData("prover")]
    [InlineData("store")]
    public async Task An_unreachable_prover_or_store_falls_back_to_checks(string mode)
    {
        if (mode == "prover")
            _proof.ImageError = new ProofUnavailable("prover down");
        else
            _proof.LookupError = new ProofUnavailable("store down");

        var result = await _svc.SubmitAsync(Change("u-" + mode, ("a.txt", "ONE\ntwo\n")));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(1, result.TestRuns);
        Assert.Equal(1, _runner.Calls);
        var stage = Assert.Single(ProofStages("u-" + mode));
        Assert.Contains("fallback:", stage["detail"][0]);
        Assert.Contains(mode == "prover" ? "prover down" : "store down", stage["detail"][0]);
    }

    [Fact]
    public async Task An_affected_impure_unit_falls_back_without_asking_the_prover()
    {
        var result = await _svc.SubmitAsync(Change("imp", ("c.txt", "new cee\n")));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(1, result.TestRuns);
        Assert.Equal(1, _runner.Calls);
        Assert.Equal(0, _proof.ImageCalls);
        Assert.Equal(0, _proof.LookupCalls);
        var stage = Assert.Single(ProofStages("imp"));
        Assert.Contains("not pure", stage["detail"][0]);
        Assert.Contains("c-unit", stage["detail"][0]);
    }

    [Fact]
    public async Task A_change_editing_the_units_rules_falls_back_to_checks()
    {
        var edited = Rules.Replace("gate = true", "gate = true\n# changed in the submission");
        var result = await _svc.SubmitAsync(Change("rules", ("tests/units.toml", edited)));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(1, result.TestRuns);
        Assert.Equal(1, _runner.Calls);
        Assert.Equal(0, _proof.ImageCalls);
        Assert.Equal(0, _proof.LookupCalls);
        var stage = Assert.Single(ProofStages("rules"));
        Assert.Contains("edits tests/units.toml", stage["detail"][0]);
    }

    [Fact]
    public async Task A_disabled_proof_gate_keeps_existing_checks_and_writes_no_proof_stage()
    {
        PushRemote(wt => Write(wt, "tests/units.toml", Rules.Replace("gate = true", "gate = false")));

        var result = await _svc.SubmitAsync(Change("off", ("a.txt", "ONE\ntwo\n")));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(1, result.TestRuns);
        Assert.Equal(1, _runner.Calls);
        Assert.Equal(0, _proof.ImageCalls);
        Assert.Equal(0, _proof.LookupCalls);
        Assert.Empty(ProofStages("off"));
    }

    [Fact]
    public async Task A_repository_without_units_rules_keeps_existing_checks_and_never_asks_the_prover()
    {
        PushRemote(wt => File.Delete(Path.Combine(wt, "tests/units.toml")));

        var result = await _svc.SubmitAsync(Change("none", ("a.txt", "ONE\ntwo\n")));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(1, result.TestRuns);
        Assert.Equal(1, _runner.Calls);
        Assert.Equal(0, _proof.ImageCalls);
        Assert.Equal(0, _proof.LookupCalls);
        Assert.Empty(ProofStages("none"));
    }

    [Fact]
    public async Task Unparseable_rules_fall_back_to_checks()
    {
        PushRemote(wt => Write(wt, "tests/units.toml", "[proof]\ngate = true\nunknown = 1\n"));

        var result = await _svc.SubmitAsync(Change("bad", ("a.txt", "ONE\ntwo\n")));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(1, result.TestRuns);
        Assert.Equal(1, _runner.Calls);
        Assert.Equal(0, _proof.ImageCalls);
        Assert.Equal(0, _proof.LookupCalls);
        var stage = Assert.Single(ProofStages("bad"));
        Assert.Contains("fallback:", stage["detail"][0]);
    }

    private sealed class FakeProofRecords : IProofRecords
    {
        public readonly ProofImage Image = new("sha256:test", "env-test", [1, 2, 3, 4]);
        public int ImageCalls { get; private set; }
        public int LookupCalls { get; private set; }
        public List<string> Keys { get; } = [];
        public List<string> Repos { get; } = [];
        public List<byte[]> PublicKeys { get; } = [];
        public ProofRecord Result { get; set; } = ProofRecord.Pass;
        public Exception? ImageError { get; set; }
        public Exception? LookupError { get; set; }

        /// <summary>When set, the next lookup waits for it, after saying that it began.</summary>
        public TaskCompletionSource? Hold { get; set; }

        public TaskCompletionSource Looking { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ProofImage> ImageAsync(CancellationToken ct)
        {
            ImageCalls++;
            return ImageError is { } e ? throw e : Task.FromResult(Image);
        }

        public async Task<ProofRecord> LookupAsync(string key, string repo, byte[] publicKey, CancellationToken ct)
        {
            if (Hold is { } hold)
            {
                Hold = null;
                Looking.TrySetResult();
                await hold.Task.WaitAsync(ct);
            }
            LookupCalls++;
            Keys.Add(key);
            Repos.Add(repo);
            PublicKeys.Add(publicKey);
            return LookupError is { } e ? throw e : Result;
        }
    }

    private sealed class ScriptedRunner : ICheckRunner
    {
        public int Calls { get; private set; }

        public int Derives { get; private set; }

        /// <summary>What a derive command does in the checkout; derives are not counted as checks.</summary>
        public Action<string>? OnDerive { get; set; }

        public Task<CheckRun> RunAsync(string dir, LandingCheck check, IReadOnlyDictionary<string, string> env, CancellationToken ct)
        {
            if (check.Command == "derive")
            {
                Derives++;
                OnDerive?.Invoke(dir);
            }
            else
            {
                Calls++;
            }
            return Task.FromResult(new CheckRun(true, [], "ok", null, TimeSpan.Zero));
        }
    }
}
