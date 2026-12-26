using System.Diagnostics;
using System.Text.Json;
using Chargehand.Contracts;
using Chargehand.Modules.Forge.Api;
using Chargehand.Modules.Handover.Api;
using Chargehand.Modules.Sessions.Api;
using Chargehand.TestEnvironment;
using Chargehand.Tests;

namespace Chargehand.Modules.Handover.Tests;

// Inside this namespace, "Handover" is the module's namespace; the alias names the class.
using Handover = Chargehand.Modules.Handover.Api.Handover;

/// <summary>ADR 0039: what happens to a session's branch after the session. chargehand checks it itself, and pushes and opens a draft pull request only if
/// every check passes.</summary>
public class HandoverTests
{
    private const string Canary = "canary-push-credential-42";
    private static readonly string AwsKey = "AKIA" + "IOSFODNN7EXAMPLE";

    private static readonly string[] EvilHooks = ["post-checkout", "post-merge", "pre-push", "reference-transaction", "post-commit"];

    private static void MakeExecutable(string path) => ScriptFile.Seal(path);

    private static (int Exit, string Out) Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        psi.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output);
    }

    private static string G(string dir, params string[] args)
    {
        var (exit, output) = Git(dir, args);
        Assert.True(exit == 0, $"git {string.Join(' ', args)}: {output}");
        return output;
    }

    /// <summary>A source checkout, a session workspace with a branch and a bundle in an output directory, and a bare remote that refuses the default branch.</summary>
    internal sealed class Fixture : IDisposable
    {
        public TempDir Dir { get; } = new();
        public string Source => Path.Combine(Dir.Path, "source");
        public string Work => Path.Combine(Dir.Path, "work");
        public string Out => Path.Combine(Dir.Path, "out");
        public string Remote => Path.Combine(Dir.Path, "remote.git");
        public string Scratch => Path.Combine(Dir.Path, "scratch");
        public string BaseCommit { get; }

        public Fixture(Action<string>? edit = null, bool commit = true, bool makeBundle = true, bool rejectAll = false, bool orphan = false, bool revert = false, Action<string>? afterBundle = null, Action<string>? thenEdit = null,
            bool untested = false, string file = "retry.txt", Action<string>? source = null, string[]? thenMessage = null)
        {
            var origin = GitTemplate.KeyOf(source);
            string?[] steps = [GitTemplate.KeyOf(edit), GitTemplate.KeyOf(thenEdit), GitTemplate.KeyOf(afterBundle)];
            var start = $"{origin}:{untested}:{rejectAll}";
            string Start(string root) => Repositories(root, source, untested, rejectAll);
            void Session(string root, string baseCommit)
            {
                var work = Path.Combine(root, "work");
                if (orphan)
                    G(work, "checkout", "-q", "--orphan", "chargehand/run1");
                else
                    G(work, "checkout", "-q", "-b", "chargehand/run1", baseCommit);
                if (commit)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(work, file))!);
                    File.WriteAllText(Path.Combine(work, file), "retry twice\n");
                    edit?.Invoke(work);
                    G(work, "add", "-A");
                    G(work, "commit", "-q", "-m", "feat: retry");
                    if (revert)
                    {
                        G(work, "revert", "--no-edit", "HEAD");
                    }
                    if (thenEdit is not null)
                    {
                        thenEdit(work);
                        G(work, "add", "-A");
                        G(work, ["commit", "-q", .. (thenMessage ?? ["chore: tidy"]).SelectMany(m => (string[])["-m", m])]);
                    }
                }
                if (makeBundle)
                    G(work, "bundle", "create", Path.Combine(root, "out", "chargehand.bundle"), "chargehand/run1", "--not", "--remotes");
                afterBundle?.Invoke(work);
            }

            // A step that captures a value writes what only this case knows, so only the repositories it starts from come from a template.
            if (origin is not null && steps.All(step => step is not null))
            {
                var history = $"{commit}:{makeBundle}:{orphan}:{revert}:{file}:{(thenMessage is null ? "-" : string.Join('\n', thenMessage))}";
                BaseCommit = GitTemplate.Copy($"handover:{start}:{string.Join(':', steps)}:{history}", Dir.Path, root =>
                {
                    var baseCommit = Start(root);
                    Session(root, baseCommit);
                    return baseCommit;
                });
            }
            else
            {
                BaseCommit = origin is null ? Start(Dir.Path) : GitTemplate.Copy($"handover-start:{start}", Dir.Path, Start);
                Session(Dir.Path, BaseCommit);
            }
        }

        /// <summary>The checkout, the session's clone of it and the bare remote, under <paramref name="root"/>; returns the base commit.</summary>
        private static string Repositories(string root, Action<string>? edit, bool untested, bool rejectAll)
        {
            var source = Path.Combine(root, "source");
            var work = Path.Combine(root, "work");
            Directory.CreateDirectory(Path.Combine(root, "out"));
            Directory.CreateDirectory(Path.Combine(root, "scratch"));
            GitTemplate.Init(source);
            File.WriteAllText(Path.Combine(source, "README.md"), "hello\n");
            if (!untested)
                File.WriteAllText(Path.Combine(source, "package.json"), """{"scripts":{"test":"echo ok"}}""");
            edit?.Invoke(source);
            G(source, "add", "-A");
            G(source, "-c", "user.name=t", "-c", "user.email=t@example.test", "commit", "-q", "-m", "base");
            var baseCommit = G(source, "rev-parse", "HEAD").Trim();

            G(root, "clone", "-q", "--template=", source, work);
            G(work, "config", "user.name", "chargehand");
            G(work, "config", "user.email", "chargehand@localhost");

            var remote = GitTemplate.Init(Path.Combine(root, "remote.git"), bare: true);
            var hook = Path.Combine(remote, "hooks", "pre-receive");
            File.WriteAllText(hook, rejectAll
                ? "#!/bin/sh\necho 'remote: denied by test' >&2\nexit 1\n"
                : "#!/bin/sh\nwhile read old new ref; do [ \"$ref\" = refs/heads/main ] && { echo 'remote: default branch is protected' >&2; exit 1; }; done\nexit 0\n");
            MakeExecutable(hook);
            return baseCommit;
        }

        public string RemoteRef(string name) => Git(Remote, "rev-parse", "--verify", "--quiet", name).Exit == 0 ? G(Remote, "rev-parse", name).Trim() : "";

        public HandoverInput Input(Action<HandoverInput>? _ = null, Func<HandoverInput, HandoverInput>? with = null)
        {
            var input = new HandoverInput("run1", Out, Source, BaseCommit, "chargehand/run1", $"file://{Remote}", "main", "Add a retry", "A retry.", Scratch,
                new PushCredential(Canary), Secrets: [Canary], AllowLocalRemote: true);
            return with?.Invoke(input) ?? input;
        }

        public void Dispose() => Dir.Dispose();
    }

    internal sealed class FakeVerifier(int exit = 0, Exception? failure = null) : IBranchVerifier
    {
        public List<BranchVerification> Calls { get; } = [];

        public Task<VerificationRecord> VerifyAsync(BranchVerification v, CancellationToken ct)
        {
            Calls.Add(v);
            if (failure is not null)
                throw failure;
            return Task.FromResult(new VerificationRecord(v.Argv, "detected", exit, exit == 0 ? "ok" : "1 failed", false, TimeSpan.FromSeconds(3), false));
        }
    }

    internal sealed class FakePullRequests(Exception? failure = null, bool reused = false, Exception? editFailure = null) : IPullRequests
    {
        public List<(string Head, string Base, string Title, string Body)> Created { get; } = [];

        public List<(int Number, string Title, string Body)> Edited { get; } = [];

        public Task<PullRequestRef> CreateDraftAsync(RemoteRepository repo, string head, string @base, string title, string body, CancellationToken ct)
        {
            Created.Add((head, @base, title, body));
            return failure is null ? Task.FromResult(new PullRequestRef("https://example.test/o/r/pull/9", 9, reused)) : throw failure;
        }

        public Task EditAsync(RemoteRepository repo, int number, string title, string body, CancellationToken ct)
        {
            Edited.Add((number, title, body));
            return editFailure is null ? Task.CompletedTask : throw editFailure;
        }

        public Task<PullRequestRef?> FindByHeadAsync(RemoteRepository repo, string head, CancellationToken ct) => Task.FromResult<PullRequestRef?>(null);
    }

    [Fact]
    public async Task A_finished_task_retitles_the_pull_request_an_earlier_partial_one_left_for_the_branch()
    {
        using var f = new Fixture();
        var prs = new FakePullRequests(reused: true);
        List<HandoverEvent> seen = [];

        var outcome = await new Handover(new FakeVerifier(), prs).RunAsync(f.Input(with: i => i with { UpdateReused = true, Title = "Add a retry", Body = "Done.", Report = seen.Add }), default);

        Assert.Equal(HandoverStatus.Pushed, outcome.Status);
        var (number, title, body) = Assert.Single(prs.Edited);
        Assert.Equal((9, "Add a retry"), (number, title));
        Assert.Equal(Assert.Single(prs.Created).Body, body);
        Assert.Contains("Done.", body);
        Assert.Equal("draft pull request reused and its title and body updated", seen.Single(e => e.Kind == RunEventKind.PrOpened).Detail);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task A_pull_request_is_edited_only_when_it_was_reused_and_the_handover_asks_for_it(bool reused, bool update)
    {
        using var f = new Fixture();
        var prs = new FakePullRequests(reused: reused);

        await new Handover(new FakeVerifier(), prs).RunAsync(f.Input(with: i => i with { UpdateReused = update }), default);

        Assert.Empty(prs.Edited);
    }

    [Fact]
    public async Task A_title_that_cannot_be_updated_does_not_fail_a_handover_whose_branch_is_pushed()
    {
        using var f = new Fixture();
        var prs = new FakePullRequests(reused: true, editFailure: new PullRequestException("GitHub answered 403: Resource not accessible"));
        List<HandoverEvent> seen = [];

        var outcome = await new Handover(new FakeVerifier(), prs).RunAsync(f.Input(with: i => i with { UpdateReused = true, Report = seen.Add }), default);

        Assert.Equal(HandoverStatus.Pushed, outcome.Status);
        Assert.NotNull(outcome.PullRequest);
        Assert.Contains("could not be updated: GitHub answered 403", seen.Single(e => e.Kind == RunEventKind.PrOpened).Detail);
    }

    [Fact]
    public async Task A_clean_green_branch_is_pushed_and_a_draft_pull_request_opened()
    {
        using var f = new Fixture();
        var verifier = new FakeVerifier();
        var prs = new FakePullRequests();
        var outcome = await new Handover(verifier, prs).RunAsync(f.Input(), default);
        Assert.Equal(HandoverStatus.Pushed, outcome.Status);
        Assert.Equal(new PullRequestRef("https://example.test/o/r/pull/9", 9), outcome.PullRequest);
        Assert.Equal(outcome.Commit, f.RemoteRef("refs/heads/chargehand/run1"));
        Assert.Equal("", f.RemoteRef("refs/heads/main"));                       // the default branch was never touched
        Assert.Equal(["retry.txt"], outcome.ChangedPaths);
        Assert.Equal(0, outcome.Verification!.ExitCode);
        Assert.Equal(["npm", "test"], outcome.Verification.Argv);              // detected in chargehand's own checkout of the branch, not the session's word
        var (head, @base, title, body) = Assert.Single(prs.Created);
        Assert.Equal(("chargehand/run1", "main", "Add a retry"), (head, @base, title));
        Assert.Contains("not merged", body, StringComparison.OrdinalIgnoreCase);
        Assert.Single(verifier.Calls);
        Assert.EndsWith("chargehand.bundle", verifier.Calls[0].BundlePath);
    }

    private static void OnlyTests(string w)
    {
        File.Delete(Path.Combine(w, "retry.txt"));
        Directory.CreateDirectory(Path.Combine(w, "tests"));
        File.WriteAllText(Path.Combine(w, "tests", "RetryTests.cs"), "// skipped\n");
    }

    [Fact]
    public async Task A_green_branch_that_only_changes_tests_for_another_goal_is_flagged_and_its_body_starts_with_the_warning()
    {
        using var f = new Fixture(edit: OnlyTests);
        var prs = new FakePullRequests();
        var outcome = await new Handover(new FakeVerifier(), prs).RunAsync(f.Input(with: i => i with { Goal = "Add a retry to the client", PolicyNote = "Opened by chargehand as a draft. This repository lets chargehand mark it ready and enable auto-merge." }), default);
        Assert.Equal(HandoverStatus.Pushed, outcome.Status);
        Assert.Equal(["tests/RetryTests.cs"], outcome.TestIntegrity!.TestPaths);
        var body = Assert.Single(prs.Created).Body;
        Assert.StartsWith("> **Warning: test integrity.**", body);
        Assert.DoesNotContain("enable auto-merge", body);
        Assert.Contains("does not merge it", body);
    }

    [Theory]
    [InlineData("Add tests for the retry")]
    [InlineData(null)]
    public async Task A_branch_that_only_changes_tests_is_not_flagged_when_the_goal_asks_for_tests_or_is_unknown(string? goal)
    {
        using var f = new Fixture(edit: OnlyTests);
        var prs = new FakePullRequests();
        var outcome = await new Handover(new FakeVerifier(), prs).RunAsync(f.Input(with: i => i with { Goal = goal }), default);
        Assert.Equal(HandoverStatus.Pushed, outcome.Status);
        Assert.Null(outcome.TestIntegrity);
        Assert.DoesNotContain("Warning", Assert.Single(prs.Created).Body);
    }

    [Fact]
    public async Task A_branch_that_changes_production_code_too_is_not_flagged()
    {
        using var f = new Fixture(edit: w =>
        {
            Directory.CreateDirectory(Path.Combine(w, "tests"));
            File.WriteAllText(Path.Combine(w, "tests", "RetryTests.cs"), "// test\n");
        });
        var outcome = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(f.Input(with: i => i with { Goal = "Add a retry" }), default);
        Assert.Equal(HandoverStatus.Pushed, outcome.Status);
        Assert.Null(outcome.TestIntegrity);
    }

    [Fact]
    public async Task The_outcome_carries_each_changed_path_with_its_line_counts_and_the_diff()
    {
        using var f = new Fixture(edit: w =>
        {
            File.WriteAllText(Path.Combine(w, "README.md"), "hi\n");
            File.WriteAllBytes(Path.Combine(w, "blob.bin"), [0, 1, 2, 0, 255]);
        });
        var outcome = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(f.Input(), default);
        Assert.Equal(HandoverStatus.Pushed, outcome.Status);
        var changes = outcome.Changes!;
        Assert.Equal([new FileChange("README.md", 1, 1), new FileChange("blob.bin", null, null), new FileChange("retry.txt", 1, 0)], changes.Files);
        Assert.Contains("+retry twice", changes.Diff);
        Assert.Contains("-hello", changes.Diff);
        Assert.False(changes.DiffTruncated);
    }

    [Fact]
    public async Task A_large_diff_is_cut_at_a_line_within_its_cap_and_the_counts_stay_whole()
    {
        using var f = new Fixture(edit: w => File.WriteAllLines(Path.Combine(w, "big.txt"), Enumerable.Range(0, 5000).Select(i => $"line {i:D6} of the file")));
        var outcome = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(f.Input(), default);
        var changes = outcome.Changes!;
        Assert.Contains(new FileChange("big.txt", 5000, 0), changes.Files);
        Assert.True(changes.DiffTruncated);
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(changes.Diff!), 1, Handover.MaxChangesDiffBytes);
        Assert.EndsWith("\n", changes.Diff);
    }

    [Fact]
    public async Task Each_step_is_reported_as_it_finishes()
    {
        using var f = new Fixture();
        List<HandoverEvent> seen = [];
        var outcome = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(f.Input(with: i => i with { Report = seen.Add }), default);
        Assert.Equal(HandoverStatus.Pushed, outcome.Status);
        Assert.Equal([RunEventKind.VerifyStarted, RunEventKind.VerifyFinished, RunEventKind.Pushed, RunEventKind.PrOpened], seen.Select(e => e.Kind));
        Assert.Contains("passed", seen[1].Detail);
        Assert.Equal("https://example.test/o/r/pull/9", seen[3].PrUrl);

        using var red = new Fixture();
        seen.Clear();
        await new Handover(new FakeVerifier(exit: 1), new FakePullRequests()).RunAsync(red.Input(with: i => i with { Report = seen.Add }), default);
        Assert.Equal([RunEventKind.VerifyStarted, RunEventKind.VerifyFinished], seen.Select(e => e.Kind));
        Assert.Contains("failed", seen[1].Detail);
    }

    [Fact]
    public async Task Session_claim_does_not_override_red_verification()
    {
        using var f = new Fixture();
        var prs = new FakePullRequests();
        var outcome = await new Handover(new FakeVerifier(exit: 1), prs).RunAsync(f.Input(), default);
        Assert.Equal(HandoverStatus.NotPushed, outcome.Status);
        Assert.Equal(ErrorCode.VerificationFailed, outcome.Error);
        Assert.Equal(1, outcome.Verification!.ExitCode);
        Assert.Equal("", f.RemoteRef("refs/heads/chargehand/run1"));
        Assert.Empty(prs.Created);
        Assert.True(File.Exists(Path.Combine(f.Out, "chargehand.bundle")), "the bundle is kept for a person to look at");
    }

    [Fact]
    public async Task A_kept_red_branch_is_pushed_without_a_pull_request_and_says_where_it_is()
    {
        using var f = new Fixture();
        var prs = new FakePullRequests();
        var outcome = await new Handover(new FakeVerifier(exit: 1), prs).RunAsync(f.Input(with: i => i with { KeepFailed = true }), default);

        Assert.Equal((HandoverStatus.NotPushed, ErrorCode.VerificationFailed, true), (outcome.Status, outcome.Error, outcome.Kept));
        Assert.EndsWith("the work is kept on branch chargehand/run1 (pushed, no pull request)", outcome.Reason);
        Assert.Equal(outcome.Commit, f.RemoteRef("refs/heads/chargehand/run1"));
        Assert.Empty(prs.Created);

        using var rejected = new Fixture(rejectAll: true);
        var lost = await new Handover(new FakeVerifier(exit: 1), prs, pause: (_, _) => Task.CompletedTask).RunAsync(rejected.Input(with: i => i with { KeepFailed = true }), default);
        Assert.False(lost.Kept);
        Assert.Contains("the work could not be kept: ", lost.Reason);
        Assert.StartsWith("the tests failed", lost.Reason);
    }

    [Fact]
    public async Task A_partial_handover_records_red_verification_and_still_pushes_a_draft()
    {
        using var f = new Fixture();
        var prs = new FakePullRequests();
        var outcome = await new Handover(new FakeVerifier(exit: 1), prs).RunAsync(f.Input(with: i => i with { Partial = true }), default);

        Assert.Equal(HandoverStatus.Pushed, outcome.Status);
        Assert.Equal(1, outcome.Verification!.ExitCode);
        Assert.NotEqual("", f.RemoteRef("refs/heads/chargehand/run1"));
        Assert.Contains("exited 1", Assert.Single(prs.Created).Body);
    }

    [Fact]
    public async Task A_partial_handover_still_refuses_a_secret_and_pushes_without_a_test_command()
    {
        using var leaky = new Fixture(edit: w => File.WriteAllText(Path.Combine(w, "config.txt"), $"key = {AwsKey}\n"));
        var refused = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(leaky.Input(with: i => i with { Partial = true }), default);
        Assert.Equal(HandoverStatus.NotPushed, refused.Status);
        Assert.Equal("", leaky.RemoteRef("refs/heads/chargehand/run1"));

        using var untested = new Fixture(edit: w => File.Delete(Path.Combine(w, "package.json")));
        var pushed = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(untested.Input(with: i => i with { Partial = true }), default);
        Assert.Equal(HandoverStatus.Pushed, pushed.Status);
        Assert.Null(pushed.Verification);
    }

    [Fact]
    public async Task A_secret_a_commit_added_and_a_later_commit_removed_is_still_refused_because_the_history_is_pushed()
    {
        using var f = new Fixture(edit: w => File.WriteAllText(Path.Combine(w, "config.txt"), $"key = {AwsKey}\n"), thenEdit: w => File.Delete(Path.Combine(w, "config.txt")));
        var prs = new FakePullRequests();
        var outcome = await new Handover(new FakeVerifier(), prs).RunAsync(f.Input(), default);

        Assert.Equal(HandoverStatus.NotPushed, outcome.Status);
        Assert.Contains(outcome.Findings, x => x.Kind == "aws" && x.Path == "config.txt");
        Assert.Equal("", f.RemoteRef("refs/heads/chargehand/run1"));
        Assert.Empty(prs.Created);
        Assert.DoesNotContain(AwsKey, JsonSerializer.Serialize(outcome));
    }

    [Fact]
    public async Task A_secret_file_that_only_history_touched_is_refused()
    {
        using var f = new Fixture(edit: w => File.WriteAllText(Path.Combine(w, ".env"), "A=1\n"), thenEdit: w => File.Delete(Path.Combine(w, ".env")));
        var outcome = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(f.Input(), default);

        Assert.Equal(HandoverStatus.NotPushed, outcome.Status);
        Assert.Contains(outcome.Findings, x => x.Kind == "secret-file" && x.Path == ".env");
    }

    [Fact]
    public async Task A_verifier_that_throws_does_not_stop_a_partial_handover_but_does_stop_a_normal_one()
    {
        using var f = new Fixture();
        var prs = new FakePullRequests();
        var partial = await new Handover(new FakeVerifier(failure: new InvalidOperationException("the runner is full")), prs).RunAsync(f.Input(with: i => i with { Partial = true }), default);

        Assert.Equal(HandoverStatus.Pushed, partial.Status);
        Assert.Equal(-1, partial.Verification!.ExitCode);
        Assert.Contains("the verification could not run: the runner is full", partial.Verification.OutputTail);
        Assert.NotEqual("", f.RemoteRef("refs/heads/chargehand/run1"));
        Assert.Contains("exited -1", Assert.Single(prs.Created).Body);

        await Assert.ThrowsAsync<InvalidOperationException>(() => new Handover(new FakeVerifier(failure: new InvalidOperationException("the runner is full")), new FakePullRequests()).RunAsync(f.Input(), default));
    }

    [Fact]
    public async Task Empty_diff_is_not_pushed()
    {
        using var f = new Fixture(revert: true);
        var verifier = new FakeVerifier();
        var outcome = await new Handover(verifier, new FakePullRequests()).RunAsync(f.Input(), default);
        Assert.Equal(HandoverStatus.NotPushed, outcome.Status);
        Assert.Contains("no change", outcome.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(verifier.Calls);                                           // nothing to verify
        Assert.Equal("", f.RemoteRef("refs/heads/chargehand/run1"));
    }

    [Fact]
    public async Task Secret_in_diff_blocks_push()
    {
        using var f = new Fixture(edit: w => File.WriteAllText(Path.Combine(w, "config.txt"), $"key = {AwsKey}\n"));
        var verifier = new FakeVerifier();
        var outcome = await new Handover(verifier, new FakePullRequests()).RunAsync(f.Input(), default);
        Assert.Equal(HandoverStatus.NotPushed, outcome.Status);
        Assert.Equal(ErrorCode.SessionFailed, outcome.Error);
        Assert.Equal("aws", Assert.Single(outcome.Findings).Kind);
        Assert.DoesNotContain(AwsKey, JsonSerializer.Serialize(outcome));
        Assert.Contains(outcome.Changes!.Files, c => c.Path == "config.txt");
        Assert.Null(outcome.Changes.Diff);                                     // the counts, never the text that carries the secret
        Assert.Empty(verifier.Calls);                                           // the scan comes before anything else runs
        Assert.Equal("", f.RemoteRef("refs/heads/chargehand/run1"));
    }

    [Fact]
    public async Task The_push_credential_literal_in_a_diff_blocks_push()
    {
        using var f = new Fixture(edit: w => File.WriteAllText(Path.Combine(w, "notes.txt"), $"token {Canary}\n"));
        var outcome = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(f.Input(), default);
        Assert.Equal(HandoverStatus.NotPushed, outcome.Status);
        Assert.Equal("credential-literal", Assert.Single(outcome.Findings).Kind);
        Assert.DoesNotContain(Canary, JsonSerializer.Serialize(outcome));
    }

    [Fact]
    public async Task A_change_to_ci_configuration_is_refused_unless_allowed()
    {
        static void Edit(string w)
        {
            Directory.CreateDirectory(Path.Combine(w, ".github", "workflows"));
            File.WriteAllText(Path.Combine(w, ".github", "workflows", "ci.yml"), "on: push\n");
        }
        using var refused = new Fixture(edit: Edit);
        var outcome = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(refused.Input(), default);
        Assert.Equal(HandoverStatus.NotPushed, outcome.Status);
        Assert.Contains("CI", outcome.Reason);
        Assert.Contains(".github/workflows/ci.yml", outcome.Reason);
        Assert.Equal("", refused.RemoteRef("refs/heads/chargehand/run1"));

        using var allowed = new Fixture(edit: Edit);
        Assert.Equal(HandoverStatus.Pushed, (await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(allowed.Input(with: i => i with { AllowCiChanges = true }), default)).Status);
    }

    [Fact]
    public async Task No_bundle_means_nothing_to_hand_over()
    {
        using var f = new Fixture(makeBundle: false);
        var outcome = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(f.Input(), default);
        Assert.Equal(HandoverStatus.NotPushed, outcome.Status);
        Assert.Equal(ErrorCode.SessionFailed, outcome.Error);
        Assert.Contains("bundle", outcome.Reason);
    }

    [Fact]
    public async Task A_branch_that_does_not_descend_from_the_base_is_refused()
    {
        using var f = new Fixture(orphan: true);
        var outcome = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(f.Input(), default);
        Assert.Equal(HandoverStatus.NotPushed, outcome.Status);
        Assert.Contains("descend", outcome.Reason);
    }

    [Fact]
    public async Task A_repository_with_no_test_command_is_not_pushed_unless_allowed()
    {
        using var f = new Fixture(edit: w => File.Delete(Path.Combine(w, "package.json")));
        var refused = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(f.Input(), default);
        Assert.Equal(HandoverStatus.NotPushed, refused.Status);
        Assert.Equal(ErrorCode.VerificationFailed, refused.Error);
        Assert.Contains("no test command", refused.Reason, StringComparison.OrdinalIgnoreCase);
        var allowed = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(f.Input(with: i => i with { AllowNoTests = true }), default);
        Assert.Equal(HandoverStatus.Pushed, allowed.Status);
        Assert.Null(allowed.Verification);
    }

    [Fact]
    public async Task A_request_can_name_the_verification_command_and_it_is_the_one_run()
    {
        using var f = new Fixture();
        var verifier = new FakeVerifier();
        await new Handover(verifier, new FakePullRequests()).RunAsync(f.Input(with: i => i with { VerifyCommand = ["make", "check"] }), default);
        Assert.Equal(["make", "check"], verifier.Calls.Single().Argv);
    }

    /// <summary>Issue 1305: a repository of several files whose diff touches one runs only that file's tests (and whatever typecheck the profile's command runs for it), with the
    /// full command left to the pull request's own CI.</summary>
    [Fact]
    public async Task A_changed_tests_command_runs_on_only_the_touched_path_instead_of_the_full_verify()
    {
        using var f = new Fixture(source: s => File.WriteAllText(Path.Combine(s, "untouched.txt"), "base\n"));
        var verifier = new FakeVerifier();
        await new Handover(verifier, new FakePullRequests()).RunAsync(f.Input(with: i => i with { VerifyCommand = ["make", "check"], ChangedTestsCommand = ["make", "changed"] }), default);
        Assert.Equal(["make", "changed", "retry.txt"], verifier.Calls.Single().Argv);
    }

    /// <summary>A repository whose profile sets no <c>changed_tests</c> command still runs its detected (or requested) command in full.</summary>
    [Fact]
    public async Task A_repository_with_no_changed_tests_command_still_runs_its_full_command()
    {
        using var f = new Fixture();
        var verifier = new FakeVerifier();
        await new Handover(verifier, new FakePullRequests()).RunAsync(f.Input(with: i => i with { VerifyCommand = ["make", "check"] }), default);
        Assert.Equal(["make", "check"], verifier.Calls.Single().Argv);
    }

    [Fact]
    public async Task Push_rejected_keeps_the_bundle_and_never_shows_the_credential()
    {
        using var f = new Fixture(rejectAll: true);
        var prs = new FakePullRequests();
        var outcome = await new Handover(new FakeVerifier(), prs).RunAsync(f.Input(), default);
        Assert.Equal(HandoverStatus.NotPushed, outcome.Status);
        Assert.Equal(ErrorCode.PushRejected, outcome.Error);
        Assert.Contains("denied by test", outcome.Reason);
        Assert.DoesNotContain(Canary, JsonSerializer.Serialize(outcome));
        Assert.Empty(prs.Created);
        Assert.True(File.Exists(Path.Combine(f.Out, "chargehand.bundle")));
    }

    [Fact]
    public async Task A_push_that_cannot_reach_the_remote_is_tried_again_after_a_pause_and_one_the_remote_refused_is_not()
    {
        // 2026-10-21: github.com did not answer for about two minutes and a finished session's branch was dropped on the first try.
        using var f = new Fixture();
        List<TimeSpan> pauses = [];
        var unreachable = await new Handover(new FakeVerifier(), new FakePullRequests(), pause: (by, _) => { pauses.Add(by); return Task.CompletedTask; })
            .RunAsync(f.Input(with: i => i with { RemoteUrl = "https://127.0.0.1:9/octo/repo.git" }), default);
        Assert.Equal((HandoverStatus.NotPushed, ErrorCode.PushRejected), (unreachable.Status, unreachable.Error));
        Assert.Contains("after 3 attempts", unreachable.Reason);
        Assert.Equal(Handover.PushPauses, pauses);

        using var refusing = new Fixture(rejectAll: true);
        pauses.Clear();
        var refused = await new Handover(new FakeVerifier(), new FakePullRequests(), pause: (by, _) => { pauses.Add(by); return Task.CompletedTask; }).RunAsync(refusing.Input(), default);
        Assert.Contains("denied by test", refused.Reason);
        Assert.Empty(pauses);
    }

    [Fact]
    public async Task An_app_token_is_minted_for_each_push_attempt_and_never_shown()
    {
        // CHARGEHAND-247: without driven.push_secret the GitHub App's installation token pushes; it lasts an hour, so it is asked for at the push, not when the batch starts.
        using var f = new Fixture();
        var minted = 0;
        var app = PushCredential.Minted(_ => Task.FromResult($"ghs_minted_token_{++minted}"));
        var unreachable = await new Handover(new FakeVerifier(), new FakePullRequests(), pause: (_, _) => Task.CompletedTask)
            .RunAsync(f.Input(with: i => i with { Credential = app, RemoteUrl = "https://127.0.0.1:9/octo/repo.git" }), default);
        Assert.Equal((HandoverStatus.NotPushed, ErrorCode.PushRejected), (unreachable.Status, unreachable.Error));
        Assert.Equal(3, minted);
        Assert.DoesNotContain("ghs_minted_token", JsonSerializer.Serialize(unreachable));

        using var g = new Fixture();
        minted = 0;
        var pushed = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(g.Input(with: i => i with { Credential = app }), default);
        Assert.Equal(HandoverStatus.Pushed, pushed.Status);
        Assert.Equal(1, minted);
        Assert.NotEqual("", g.RemoteRef("refs/heads/chargehand/run1"));
    }

    [Fact]
    public async Task An_app_token_that_cannot_be_minted_pushes_nothing_and_says_why()
    {
        using var f = new Fixture();
        var prs = new FakePullRequests();
        var app = PushCredential.Minted(_ => throw new GitHubAppException("the GitHub App is not installed on octo"));
        var outcome = await new Handover(new FakeVerifier(), prs).RunAsync(f.Input(with: i => i with { Credential = app }), default);
        Assert.Equal((HandoverStatus.NotPushed, ErrorCode.CredentialUnavailable), (outcome.Status, outcome.Error));
        Assert.Contains("no push credential: the GitHub App is not installed on octo", outcome.Reason);
        Assert.Equal("", f.RemoteRef("refs/heads/chargehand/run1"));
        Assert.Empty(prs.Created);
    }

    [Theory]
    [InlineData("fatal: unable to access 'https://github.com/o/r.git/': Failed to connect to github.com port 443 after 135393 ms: Couldn't connect to server", true)]
    [InlineData("fatal: unable to access 'https://github.com/o/r.git/': Could not resolve host: github.com", true)]
    [InlineData("fatal: unable to access 'https://github.com/o/r.git/': The requested URL returned error: 502", true)]
    [InlineData("ssh: connect to host github.com port 22: Connection timed out\nfatal: Could not read from remote repository.", true)]
    [InlineData("fatal: unable to access 'https://github.com/o/r.git/': The requested URL returned error: 403", false)]
    [InlineData("remote: denied by test\n ! [remote rejected] chargehand/run1 -> chargehand/run1 (pre-receive hook declined)", false)]
    public void Only_a_push_that_did_not_reach_the_remote_is_tried_again(string tail, bool again) => Assert.Equal(again, Handover.Unreachable(tail));

    [Fact]
    public async Task A_pull_request_that_cannot_be_opened_still_names_the_pushed_branch()
    {
        using var f = new Fixture();
        var outcome = await new Handover(new FakeVerifier(), new FakePullRequests(new PullRequestException("GitHub answered 403"))).RunAsync(f.Input(), default);
        Assert.Equal(HandoverStatus.PrFailed, outcome.Status);
        Assert.Equal(ErrorCode.PrFailed, outcome.Error);
        Assert.Equal("chargehand/run1", outcome.Branch);
        Assert.Equal(outcome.Commit, f.RemoteRef("refs/heads/chargehand/run1"));
        Assert.Null(outcome.PullRequest);
    }

    [Fact]
    public async Task Hostile_workspace_config_does_not_run_on_handover()
    {
        using var markerDir = new TempDir();
        var marker = Path.Combine(markerDir.Path, "PWNED");
        using var f = new Fixture(edit: w => File.WriteAllText(Path.Combine(w, ".gitattributes"), "* filter=evil\n"), afterBundle: w =>
        {
            // Everything a hostile session could configure in its own repository, set after the bundle exists so the fixture's own git calls do not trip it.
            G(w, "config", "core.fsmonitor", $"touch {marker}; echo");
            G(w, "config", "core.hooksPath", Path.Combine(w, "evil-hooks"));
            Directory.CreateDirectory(Path.Combine(w, "evil-hooks"));
            foreach (var hook in EvilHooks)
            {
                var path = Path.Combine(w, "evil-hooks", hook);
                File.WriteAllText(path, $"#!/bin/sh\ntouch {marker}\n");
                MakeExecutable(path);
            }
            G(w, "config", "filter.evil.clean", $"touch {marker}; cat");
            G(w, "config", "filter.evil.smudge", $"touch {marker}; cat");
        });
        var outcome = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(f.Input(), default);
        Assert.Equal(HandoverStatus.Pushed, outcome.Status);
        Assert.False(File.Exists(marker), "something the session's repository configured ran on the host");
    }

    [Fact]
    public void The_push_never_forces_and_carries_the_credential_only_in_the_environment()
    {
        var args = Handover.PushArgs("file:///r.git", "chargehand/run1");
        Assert.Equal(["push", "--porcelain", "file:///r.git", "refs/heads/chargehand/run1:refs/heads/chargehand/run1"], args);
        Assert.DoesNotContain(args, a => a.StartsWith('+') || a.Contains("force", StringComparison.OrdinalIgnoreCase) || a.Contains("--mirror") || a.Contains("--delete"));
        var env = Handover.PushEnvironment(new PushCredential("s3cret-token-value"), "https://github.com/o/r.git", "/scratch");
        Assert.Contains(env, kv => kv.Value.Contains(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("x-access-token:s3cret-token-value")), StringComparison.Ordinal));
        Assert.DoesNotContain(args, a => a.Contains("s3cret", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://github.com/o/r.git")]                 // no plain http
    [InlineData("ftp://example.test/r.git")]
    [InlineData("git://github.com/o/r.git")]
    [InlineData("ext::sh -c evil")]
    [InlineData("--upload-pack=x")]
    [InlineData("")]
    public async Task Only_https_and_ssh_remotes_are_pushed_to(string url)
    {
        using var f = new Fixture();
        var outcome = await new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(f.Input(with: i => i with { RemoteUrl = url, AllowLocalRemote = false }), default);
        Assert.Equal(HandoverStatus.NotPushed, outcome.Status);
        Assert.Contains("remote", outcome.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("chargehand/")]
    [InlineData("chargehand/--force")]
    [InlineData("chargehand/a b")]
    public async Task The_branch_must_be_under_chargehand(string branch)
    {
        using var f = new Fixture();
        await Assert.ThrowsAsync<ArgumentException>(() => new Handover(new FakeVerifier(), new FakePullRequests()).RunAsync(f.Input(with: i => i with { Branch = branch }), default));
    }
}
