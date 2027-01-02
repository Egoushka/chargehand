using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;
using Chargehand.Tests;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>The landing service end to end over real git: a bare "remote" stands for GitHub, the service holds its own main, agents are clones that push
/// their commit to the service's store and wait for a verdict.</summary>
public sealed partial class LandingServiceTests : IDisposable
{
    private const string Repo = "owner/app";
    private static readonly LandingCheck Unit = new("unit", "run-tests");
    private readonly TempDir _dir = new();
    private readonly string _remote;
    private readonly ScriptedRunner _runner = new();
    private readonly RecordingReporter _reporter = new();
    private LandingService _svc;
    private int _agents;

    public LandingServiceTests()
    {
        _remote = Path.Combine(_dir.Path, "remote.git");
        SeededRemote.Copy(_dir.Path, "agent-0", ("a.txt", "one\ntwo\nthree\n"), ("b.txt", "alpha\nbeta\ngamma\n"));
        _agents = 1;
        _svc = NewService(new GitMirror());
        _svc.InitRepoAsync(Repo, _remote).GetAwaiter().GetResult();
    }

    public void Dispose() => _dir.Dispose();

    private LandingService NewService(ILandingMirror? mirror, IReadOnlyList<string>? terms = null) =>
        new(new LandingOptions(Path.Combine(_dir.Path, "svc"), Terms: terms), mirror, _runner, _reporter);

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

    private string Clone()
    {
        var path = Path.Combine(_dir.Path, "agent-" + _agents++);
        Git(_dir.Path, "clone", "-q", _remote, path);
        return path;
    }

    /// <summary>An agent's work: a clone of the remote as it is now, one commit that sets files, pushed to the service's store as <c>refs/landing/id</c>.</summary>
    private LandSubmission Change(string id, params (string File, string Content)[] files)
    {
        var wt = Clone();
        foreach (var (file, content) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(wt, file))!);
            File.WriteAllText(Path.Combine(wt, file), content);
        }
        Git(wt, "add", "-A");
        Git(wt, "commit", "-q", "-m", "change " + id);
        Git(wt, "push", "-q", _svc.DirOf(Repo), $"HEAD:refs/landing/{id}");
        return new LandSubmission(Repo, id, Git(wt, "rev-parse", "HEAD"), [Unit]);
    }

    /// <summary>A test that is red on main already: pushed to the saved copy by someone else, which the service follows.</summary>
    private void PlantRedOnMain()
    {
        var other = Clone();
        File.WriteAllText(Path.Combine(other, "red.txt"), "tests/test_a.py::test_x\n");
        Git(other, "add", "-A");
        Git(other, "commit", "-q", "-m", "plant a red test");
        Git(other, "push", "-q", "origin", "HEAD:refs/heads/main");
    }

    private string RemoteMain() => Git(_remote, "rev-parse", "refs/heads/main");

    private string ServiceMain() => Git(_svc.DirOf(Repo), "rev-parse", "refs/heads/main");

    [Fact]
    public async Task Two_submitters_initialising_the_same_new_repository_both_find_a_complete_store()
    {
        // The second caller used to get "ok" while the first was still running `git init`, and pushed into a directory that was not a repository yet.
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            await _svc.InitRepoAsync("o/fresh", _remote);
            return GitRunner.RunAsync(_svc.DirOf("o/fresh"), ["rev-parse", "--verify", "refs/heads/main"], CancellationToken.None).GetAwaiter().GetResult().ExitCode;
        })));
        Assert.All(results, code => Assert.Equal(0, code));
    }

    [Fact]
    public async Task Two_changes_against_the_same_main_both_land_and_the_mirror_equals_the_service_main()
    {
        var one = Change("c1", ("a.txt", "ONE\ntwo\nthree\n"));
        var two = Change("c2", ("b.txt", "alpha\nbeta\nGAMMA\n"));

        var results = await Task.WhenAll(_svc.SubmitAsync(one), _svc.SubmitAsync(two));

        Assert.All(results, r => Assert.Equal(LandOutcome.Landed, r.Outcome));
        Assert.Equal(ServiceMain(), RemoteMain());
        var tree = Git(_remote, "ls-tree", "-r", "refs/heads/main", "--name-only");
        Assert.Contains("a.txt", tree);
        Assert.Equal("ONE", Git(_remote, "show", "refs/heads/main:a.txt").Split('\n')[0]);
        Assert.EndsWith("GAMMA", Git(_remote, "show", "refs/heads/main:b.txt"));
        Assert.All(results, r => Assert.Equal("pushed", r.Mirror));
    }

    [Fact]
    public async Task A_landed_merge_commit_uses_a_github_noreply_committer()
    {
        var one = Change("n1", ("a.txt", "ONE\ntwo\nthree\n"));
        var two = Change("n2", ("b.txt", "alpha\nbeta\nGAMMA\n"));
        Assert.Equal(LandOutcome.Landed, (await _svc.SubmitAsync(one)).Outcome);
        Assert.Equal(LandOutcome.Landed, (await _svc.SubmitAsync(two)).Outcome);

        var committerEmail = Git(_remote, "log", "-1", "--format=%ce", "refs/heads/main");
        Assert.Matches(@"^([^ @]+@users\.noreply\.github\.com|noreply@github\.com)$", committerEmail);
        Assert.Equal("agent@example.invalid", Git(_remote, "log", "-1", "--format=%ae", "refs/heads/main"));
    }

    [Fact]
    public async Task A_real_overlap_is_rejected_naming_the_files_and_the_other_change()
    {
        var one = Change("o1", ("a.txt", "ONE\ntwo\nthree\n"));
        var two = Change("o2", ("a.txt", "uno\ntwo\nthree\n"));

        var first = await _svc.SubmitAsync(one);
        var second = await _svc.SubmitAsync(two);

        Assert.Equal(LandOutcome.Landed, first.Outcome);
        Assert.Equal(LandOutcome.Rejected, second.Outcome);
        Assert.Equal("conflict", second.Reason);
        Assert.Equal(["a.txt"], second.Files);
        Assert.Contains("change o1", second.OtherChange);
        Assert.Equal(ServiceMain(), RemoteMain());
    }

    [Fact]
    public async Task A_moved_main_is_the_services_problem_not_the_submitters()
    {
        var late = Change("late", ("b.txt", "alpha\nbeta\nGAMMA\n"));
        await _svc.SubmitAsync(Change("early", ("a.txt", "ONE\ntwo\nthree\n")));

        var result = await _svc.SubmitAsync(late);

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal("1", Git(_remote, "rev-list", "--count", $"{result.Commit}^..{result.Commit}"));
        Assert.Equal("ONE", Git(_remote, "show", "refs/heads/main:a.txt").Split('\n')[0]);
    }

    [Fact]
    public async Task The_same_tree_is_never_checked_twice()
    {
        _runner.RedFile = "red.txt";
        var change = Change("red1", ("red.txt", "tests/x.py::test_x\n"));
        var first = await _svc.SubmitAsync(change);
        var again = await _svc.SubmitAsync(change with { Id = "red2" });

        Assert.Equal("red", first.Reason);
        Assert.Equal(first.Reason, again.Reason);
        Assert.Equal(2, first.TestRuns);
        Assert.Equal(0, again.TestRuns);
    }

    [Fact]
    public async Task A_tree_proven_green_before_is_landed_without_a_run()
    {
        var change = Change("pre", ("c.txt", "c\n"));
        var tree = Git(_svc.DirOf(Repo), "rev-parse", change.Head + "^{tree}");
        _svc.Verdicts.Record(Repo, tree, Unit, passed: true, []);

        var result = await _svc.SubmitAsync(change);

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(0, result.TestRuns);
        Assert.Equal(0, _runner.Calls);
    }

    [Fact]
    public async Task A_test_already_red_on_main_does_not_block_an_unrelated_change_and_files_one_item()
    {
        PlantRedOnMain();
        _runner.RedFile = "red.txt";
        var before = _reporter.Filed.Count;

        var one = await _svc.SubmitAsync(Change("u1", ("c.txt", "c\n")));
        var two = await _svc.SubmitAsync(Change("u2", ("d.txt", "d\n")));

        Assert.True(one.Outcome == LandOutcome.Landed, $"{one.Reason}: {one.Detail}");
        Assert.Equal(LandOutcome.Landed, two.Outcome);
        Assert.Equal(["tests/test_a.py::test_x"], one.Excluded);
        Assert.Equal(1, _reporter.Filed.Count - before);
    }

    /// <summary>A check that picks its tests from the diff between LAND_BASE and LAND_HEAD selects none when both name main, so it passes on main whatever is red there.</summary>
    [Fact]
    public async Task The_baseline_run_on_main_is_given_the_change_as_its_scope()
    {
        PlantRedOnMain();
        _runner.RedFile = "red.txt";

        var landed = await _svc.SubmitAsync(Change("scope1", ("c.txt", "c\n")));

        Assert.Equal(LandOutcome.Landed, landed.Outcome);
        var onMain = Assert.Single(_runner.Runs, r => r.Dir.EndsWith("main", StringComparison.Ordinal));
        var onChange = Assert.Single(_runner.Runs, r => r.Dir.EndsWith("merged", StringComparison.Ordinal));
        Assert.NotEqual(onMain.Env["LAND_BASE"], onMain.Env["LAND_HEAD"]);
        Assert.Equal(onChange.Env["LAND_HEAD"], onMain.Env["LAND_HEAD"]);
        Assert.Equal(onChange.Env["LAND_BASE"], onMain.Env["LAND_BASE"]);
    }

    [Fact]
    public async Task A_red_test_the_change_touches_still_blocks_it()
    {
        PlantRedOnMain();
        _runner.RedFile = "red.txt";

        var result = await _svc.SubmitAsync(Change("own", ("tests/test_a.py", "print('edited')\n")));

        Assert.Equal("red", result.Reason);
        Assert.Equal(["tests/test_a.py::test_x"], result.FailedTests);
    }

    /// <summary>A build that breaks on the box's own compiler fails on main as well and names no test: nothing was tested, so nothing may land (2026-12-24,
    /// three landings went through with their only check dropped as "red on main").</summary>
    [Fact]
    public async Task A_change_whose_only_check_names_no_test_and_fails_on_main_too_is_held_as_could_not_test()
    {
        _runner.FailUnnamed = _ => true;
        var before = ServiceMain();
        var change = Change("nt1", ("c.txt", "c\n"));

        var result = await _svc.SubmitAsync(change);

        Assert.Equal((LandOutcome.Held, "could-not-test"), (result.Outcome, result.Reason));
        Assert.Contains("unit", result.Detail);
        Assert.Contains("linker not found", result.Detail);
        Assert.Equal(before, ServiceMain());

        // The same change lands once the environment is repaired: the failure is not kept as a verdict for the tree.
        _runner.FailUnnamed = null;
        Git(_svc.DirOf(Repo), "update-ref", $"refs/landing/{change.Id}", change.Head);
        Assert.Equal(LandOutcome.Landed, (await _svc.SubmitAsync(change)).Outcome);
    }

    /// <summary>brickyard's check is <c>cargo test --quiet</c>, which names a failed test only in the heading over its output.</summary>
    [Fact]
    public async Task A_quiet_cargo_run_names_its_failed_tests_and_a_broken_build_names_none()
    {
        File.WriteAllText(Path.Combine(_dir.Path, "red.txt"), "running 2 tests\n.F\nfailures:\n\n---- rank::keeps_order stdout ----\nthread panicked\n\nfailures:\n    rank::keeps_order\n\ntest result: FAILED.\n");
        File.WriteAllText(Path.Combine(_dir.Path, "broken.txt"), "error: failed to run custom build command for `ring v0.17.14`\n");
        var env = new Dictionary<string, string>();

        var red = await new ProcessCheckRunner().RunAsync(_dir.Path, new LandingCheck("red", "sh -c \"cat red.txt; exit 101\""), env, CancellationToken.None);
        var broken = await new ProcessCheckRunner().RunAsync(_dir.Path, new LandingCheck("broken", "sh -c \"cat broken.txt; exit 101\""), env, CancellationToken.None);

        Assert.Equal(["rank::keeps_order"], red.Failed);
        Assert.Empty(broken.Failed);
    }

    [Fact]
    public async Task One_check_that_ran_is_enough_when_another_could_not_build_on_main_either()
    {
        _runner.FailUnnamed = c => c.Id == "build";
        var change = Change("nt2", ("c.txt", "c\n"));

        var result = await _svc.SubmitAsync(change with { Checks = [new LandingCheck("build", "build"), .. change.Checks] });

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(["build"], result.Excluded);
    }

    [Fact]
    public async Task A_planted_secret_is_refused_before_anything_is_saved()
    {
        var remoteBefore = RemoteMain();
        var fake = "ghp_" + new string('A', 40);

        var result = await _svc.SubmitAsync(Change("leak", ("conf.txt", $"token = {fake}\n")));

        Assert.Equal(LandOutcome.Rejected, result.Outcome);
        Assert.Equal("scan", result.Reason);
        Assert.Equal(["conf.txt"], result.Files);
        Assert.DoesNotContain(fake, result.Detail);
        Assert.Equal(remoteBefore, RemoteMain());
        Assert.Equal(remoteBefore, ServiceMain());
        Assert.Equal(0, _runner.Calls);
    }

    [Fact]
    public async Task A_private_term_is_refused_too()
    {
        _svc = NewService(new GitMirror(), ["Secret Employer"]);

        var result = await _svc.SubmitAsync(Change("term", ("n.txt", "built for secret employer\n")));

        Assert.Equal("scan", result.Reason);
        Assert.Equal(["private-term"], Assert.Single(_svc.Ledger.Rows("verdict", "term"))["detail"].Select(d => d.Replace("found: ", "")));
    }

    [Fact]
    public async Task An_infra_error_is_retried_by_the_service_and_two_in_a_row_hold_instead_of_failing()
    {
        _runner.InfraTimes = 1;
        var ok = await _svc.SubmitAsync(Change("i1", ("c.txt", "c\n")));
        _runner.InfraTimes = int.MaxValue;
        var held = await _svc.SubmitAsync(Change("i2", ("d.txt", "d\n")));

        Assert.Equal(LandOutcome.Landed, ok.Outcome);
        Assert.Equal(2, ok.TestRuns);
        Assert.Equal(LandOutcome.Held, held.Outcome);
        Assert.Equal("infra", held.Reason);
    }

    [Fact]
    public async Task A_landing_that_throws_anything_is_held_and_the_repository_queue_goes_on()
    {
        _runner.ThrowOnce = new UnauthorizedAccessException("no rights to the checkout");
        var broken = await _svc.SubmitAsync(Change("w1", ("c.txt", "c\n"))).WaitAsync(TimeSpan.FromMinutes(1));
        var next = await _svc.SubmitAsync(Change("w2", ("d.txt", "d\n"))).WaitAsync(TimeSpan.FromMinutes(1));

        Assert.Equal((LandOutcome.Held, "error"), (broken.Outcome, broken.Reason));
        Assert.Equal(LandOutcome.Landed, next.Outcome);
    }

    [Fact]
    public async Task A_drain_exception_after_main_moved_writes_a_landed_verdict_row()
    {
        var clock = new ThrowNextClock();
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new ArmClockOnPush(new GitMirror(), clock.Arm), _runner, clock: clock);
        await svc.InitRepoAsync(Repo, _remote);
        var change = Change("drain-after-main", ("c.txt", "c\n"));

        var result = await svc.SubmitAsync(change).WaitAsync(TimeSpan.FromMinutes(1));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(ServiceMain(), result.Commit);
        var row = Assert.Single(svc.Ledger.Rows("verdict", change.Id));
        Assert.Equal("landed", row["outcome"][0]);
        Assert.Equal(ServiceMain(), row["commit"][0]);
    }

    [Fact]
    public async Task A_held_landing_runs_again_when_the_same_id_is_submitted_again()
    {
        var change = Change("k1", ("c.txt", "c\n"));
        _runner.InfraTimes = 2;
        var held = await _svc.SubmitAsync(change);
        Git(_svc.DirOf(Repo), "update-ref", $"refs/landing/{change.Id}", change.Head);
        var again = await _svc.SubmitAsync(change);

        Assert.Equal((LandOutcome.Held, "infra"), (held.Outcome, held.Reason));
        Assert.Equal(LandOutcome.Landed, again.Outcome);
    }

    /// <summary>Derived files are regenerated on the merged commit and land with the change; when nothing derived moved, nothing extra lands.</summary>
    [Fact]
    public async Task A_derive_command_that_commits_lands_its_commit_with_the_change_and_a_quiet_one_adds_nothing()
    {
        // Stands for `ws context land`: gen.txt mirrors a.txt, committed only when it is out of date.
        _runner.OnDerive = dir =>
        {
            var want = File.ReadAllText(Path.Combine(dir, "a.txt"));
            var gen = Path.Combine(dir, "gen.txt");
            if (File.Exists(gen) && File.ReadAllText(gen) == want)
                return;
            File.WriteAllText(gen, want);
            Git(dir, "add", "gen.txt");
            Git(dir, "commit", "-q", "-m", "chore: regenerate gen");
        };
        var derive = new[] { new LandingCheck("gen", "derive --base {base}") };
        var before = ServiceMain();

        var first = await _svc.SubmitAsync(Change("d1", ("a.txt", "new source\n")) with { Derive = derive });
        var second = await _svc.SubmitAsync(Change("d2", ("b.txt", "other\n")) with { Derive = derive });

        Assert.Equal((LandOutcome.Landed, "landed"), (first.Outcome, first.Reason));
        Assert.Equal(before, first.Base);
        Assert.Equal("new source\n", Git(_svc.DirOf(Repo), "show", "refs/heads/main:gen.txt") + "\n");
        Assert.Equal("2", Git(_svc.DirOf(Repo), "rev-list", "--count", $"{before}..{first.Commit}"));
        Assert.Equal((LandOutcome.Landed, "landed"), (second.Outcome, second.Reason));
        Assert.Equal(first.Commit, second.Base);
        Assert.Equal(first.Base, _svc.Recorded("d1")!.Base);
        using var wire = JsonDocument.Parse(LandingWire.Result(first));
        Assert.Equal(before, wire.RootElement.GetProperty("base").GetString());
        Assert.Equal("1", Git(_svc.DirOf(Repo), "rev-list", "--count", $"{first.Commit}..{second.Commit}"));
        Assert.Contains(_runner.Runs, r => r.Env["LAND_BASE"] == before);
    }

    [Fact]
    public async Task An_already_landed_commit_reports_no_base_so_consumers_keep_the_parent_fallback()
    {
        var change = Change("a1", ("c.txt", "c\n"));
        var first = await _svc.SubmitAsync(change);
        var again = await _svc.SubmitAsync(change with { Id = "a2" });

        Assert.Equal((LandOutcome.Landed, "landed"), (first.Outcome, first.Reason));
        Assert.NotNull(first.Base);
        Assert.NotEqual(first.Commit, first.Base);
        Assert.Equal((LandOutcome.Landed, "already-landed"), (again.Outcome, again.Reason));
        Assert.Null(again.Base);
        Assert.Null(_svc.Recorded("a2")!.Base);
        using var wire = JsonDocument.Parse(LandingWire.Result(again));
        Assert.False(wire.RootElement.TryGetProperty("base", out _));
    }

    [Fact]
    public async Task A_failing_derive_command_rejects_the_landing_and_main_does_not_move()
    {
        _runner.FailWith = ["x"];
        _runner.OnDerive = null;
        var before = ServiceMain();
        var r = await _svc.SubmitAsync(Change("d3", ("a.txt", "z\n")) with { Derive = [new LandingCheck("gen", "run-gen")], Checks = [] });
        Assert.Equal((LandOutcome.Rejected, "derive"), (r.Outcome, r.Reason));
        Assert.Equal(before, ServiceMain());
    }

    [Fact]
    public async Task The_services_required_checks_run_whatever_the_submitter_sent()
    {
        File.WriteAllText(Path.Combine(_dir.Path, "svc", "required.json"), """{"owner/app": [{"id": "floor", "command": "the-real-suite"}]}""");
        _runner.RedFile = "red.txt";
        var none = await _svc.SubmitAsync(Change("q1", ("red.txt", "t_floor\n")) with { Checks = [] });
        var rewritten = await _svc.SubmitAsync(Change("q2", ("red.txt", "t_floor\n"), ("d.txt", "d\n")) with { Checks = [new LandingCheck("floor", "true")] });

        Assert.Equal((LandOutcome.Rejected, "red"), (none.Outcome, none.Reason));
        Assert.Equal((LandOutcome.Rejected, "red"), (rewritten.Outcome, rewritten.Reason));
        Assert.NotEmpty(_runner.Commands);
        Assert.All(_runner.Commands, c => Assert.Equal("the-real-suite", c));
    }

    [Fact]
    public async Task Required_check_runs_despite_a_pass_recorded_by_a_caller()
    {
        const string command = "the-real-suite";
        File.WriteAllText(Path.Combine(_dir.Path, "svc", "required.json"), """{"owner/app": [{"id": "floor", "command": "the-real-suite"}]}""");
        _runner.RedFile = "red.txt";
        var change = Change("recorded", ("red.txt", "t_floor\n")) with { Checks = [] };
        var tree = Git(_svc.DirOf(Repo), "rev-parse", change.Head + "^{tree}");
        var socket = Path.Combine(_dir.Path, "land.sock");
        using var stop = new CancellationTokenSource();
        var server = new LandingSocketServer(_svc, socket).RunAsync(stop.Token);
        while (!File.Exists(socket))
            await Task.Delay(10);
        try
        {
            var reply = await AskAsync(socket, $"{{\"op\":\"record\",\"repo\":\"{Repo}\",\"tree\":\"{tree}\",\"check\":{{\"id\":\"floor\",\"command\":\"{command}\"}},\"passed\":true}}");
            Assert.True(reply.GetProperty("ok").GetBoolean());

            var result = await _svc.SubmitAsync(change);

            Assert.Equal((LandOutcome.Rejected, "red"), (result.Outcome, result.Reason));
            Assert.NotEmpty(_runner.Commands);
            Assert.All(_runner.Commands, c => Assert.Equal(command, c));
        }
        finally
        {
            await stop.CancelAsync();
            await server;
        }
    }

    [Theory]
    [InlineData("""{"Owner/App": [{"id": "floor", "command": "the-real-suite"}]}""", "red", "Rejected")]   // the repository under another case keeps its floor
    [InlineData("""{"owner/app": [{"id": "floor", "command": ""}]}""", "error", "Held")]                   // an empty command would fail on main too and be excluded
    [InlineData("""{"owner/app": [{"id": "floor"}]}""", "error", "Held")]
    [InlineData("""{"owner/app": """, "error", "Held")]                                                     // a file that cannot be parsed is not "no floor"
    public async Task The_floor_is_not_skipped_by_spelling_or_a_broken_file(string file, string reason, string outcome)
    {
        File.WriteAllText(Path.Combine(_dir.Path, "svc", "required.json"), file);
        _runner.RedFile = "red.txt";
        var res = await _svc.SubmitAsync(Change("f1", ("red.txt", "t_floor2\n")) with { Checks = [] });

        Assert.Equal((outcome, reason), (res.Outcome.ToString(), res.Reason));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("dangling")]
    [InlineData("no-entry")]
    public async Task Required_checks_that_are_empty_or_dangling_are_reported(string shape)
    {
        var required = Path.Combine(_dir.Path, "svc", "required.json");
        if (shape == "dangling")
            File.CreateSymbolicLink(required, Path.Combine(_dir.Path, "svc", "missing.json"));
        else
            File.WriteAllText(required, shape == "empty" ? """{"owner/app":[]}""" : """{"other/repo":[]}""");
        var result = await _svc.SubmitAsync(Change("e1", ("c.txt", "c\n")) with { Checks = [] });

        if (shape == "no-entry")
            Assert.Equal(LandOutcome.Landed, result.Outcome);
        else
        {
            Assert.Equal((LandOutcome.Held, "error"), (result.Outcome, result.Reason));
            Assert.Contains(shape, result.Detail);
        }
    }

    [Theory]
    [InlineData("owner/./app")]
    [InlineData("owner//app")]
    [InlineData("owner/app/../app")]
    [InlineData("../app")]
    [InlineData("owner/..")]
    public async Task Another_spelling_of_a_repository_is_refused_so_it_cannot_land_without_the_floor(string alias)
    {
        File.WriteAllText(Path.Combine(_dir.Path, "svc", "required.json"), """{"owner/app": [{"id": "floor", "command": "the-real-suite"}]}""");
        _runner.RedFile = "red.txt";
        var res = await _svc.SubmitAsync(Change("a1", ("red.txt", "t_alias\n")) with { Repo = alias, Checks = [] });

        Assert.Equal((LandOutcome.Rejected, "invalid"), (res.Outcome, res.Reason));
    }

    [Fact]
    public async Task A_check_that_leaves_a_child_holding_its_pipes_still_gets_its_verdict()
    {
        var run = await new ProcessCheckRunner().RunAsync(_dir.Path, new LandingCheck("leaky", "sh -c \"sleep 120 & echo done\""), new Dictionary<string, string>(), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(30)); // the child outlives this wait: only a bounded drain returns in time

        Assert.True(run.Passed);
        Assert.Equal("done", run.Tail);
    }

    [Fact]
    public async Task A_resource_phrase_in_the_output_is_infra_only_when_no_failed_test_is_named()
    {
        // a passing test's own made-up error line, then a real failure in node's spec form: a verdict, not a retry
        _dir.Write("red.sh", "echo 'mirror append failed: ENOSPC: no space left on device'\nprintf '\\342\\234\\226 the cap stops the session (12.5ms)\\n'\nexit 1\n");
        _dir.Write("full.sh", "echo 'write failed: No space left on device'\nexit 1\n");
        var runner = new ProcessCheckRunner();

        var red = await runner.RunAsync(_dir.Path, new LandingCheck("units", "sh red.sh"), new Dictionary<string, string>(), CancellationToken.None);
        var full = await runner.RunAsync(_dir.Path, new LandingCheck("units", "sh full.sh"), new Dictionary<string, string>(), CancellationToken.None);

        Assert.Null(red.Infra);
        Assert.Equal(["the cap stops the session"], red.Failed);
        Assert.Equal("resource: No space left on device", full.Infra);
    }

    [Fact]
    public async Task Each_landing_has_exactly_one_verdict_event_and_a_report_from_the_ledger()
    {
        await Task.WhenAll(_svc.SubmitAsync(Change("v1", ("c.txt", "c\n"))), _svc.SubmitAsync(Change("v2", ("d.txt", "d\n"))));

        foreach (var id in new[] { "v1", "v2" })
            Assert.Single(_svc.Ledger.Rows("verdict", id));
        var report = _svc.Report("v1");
        Assert.NotNull(report);
        Assert.Contains("landed", report);
        Assert.Contains("owner/app", report);
    }

    [Fact]
    public async Task A_change_pushed_to_the_saved_copy_by_someone_else_is_followed()
    {
        var other = Clone();
        File.WriteAllText(Path.Combine(other, "outside.txt"), "x\n");
        Git(other, "add", "-A");
        Git(other, "commit", "-q", "-m", "outside");
        Git(other, "push", "-q", "origin", "HEAD:refs/heads/main");

        var result = await _svc.SubmitAsync(Change("after", ("c.txt", "c\n")));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(ServiceMain(), RemoteMain());
        Assert.Contains("outside.txt", Git(_remote, "ls-tree", "-r", "--name-only", "refs/heads/main"));
    }

    [Fact]
    public async Task An_unreachable_mirror_holds_the_landing_main_does_not_run_ahead_and_the_next_landing_pushes()
    {
        var flaky = new FlakyMirror(new GitMirror()) { FailPushes = 10, FailWith = PushState.Unreachable };
        _svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")) { MirrorRetryDelays = NoDelay }, flaky, _runner, _reporter);
        var before = ServiceMain();
        var first = await _svc.SubmitAsync(Change("m1", ("c.txt", "c\n")));
        Assert.Equal((LandOutcome.Held, "mirror-unreachable", "not-pushed"), (first.Outcome, first.Reason, first.Mirror));
        Assert.Null(first.Commit);
        Assert.Equal(before, ServiceMain());
        Assert.Equal(before, RemoteMain());

        flaky.FailPushes = 0;
        var second = await _svc.SubmitAsync(Change("m2", ("d.txt", "d\n")));

        Assert.Equal(("pushed", LandOutcome.Landed), (second.Mirror, second.Outcome));
        Assert.Equal(ServiceMain(), RemoteMain());
        Assert.Contains("d.txt", Git(_remote, "ls-tree", "-r", "--name-only", "refs/heads/main"));
        Assert.DoesNotContain("c.txt", Git(_remote, "ls-tree", "-r", "--name-only", "refs/heads/main"));
    }

    [Fact]
    public async Task A_push_that_fails_once_is_retried_with_backoff_and_the_landing_lands()
    {
        var flaky = new FlakyMirror(new GitMirror()) { FailPushes = 1, FailWith = PushState.Unreachable };
        _svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")) { MirrorRetryDelays = NoDelay }, flaky, _runner, _reporter);

        var result = await _svc.SubmitAsync(Change("retry1", ("c.txt", "c\n")));

        Assert.Equal((LandOutcome.Landed, "pushed"), (result.Outcome, result.Mirror));
        Assert.Equal(ServiceMain(), RemoteMain());
    }

    [Fact]
    public async Task A_refusal_by_a_github_rule_is_held_with_the_reason_and_lands_once_github_accepts()
    {
        var refused = new FlakyMirror(new GitMirror()) { FailPushes = 1, FailWith = PushState.Refused, Message = "remote: - Required status check \"fast-tier\" is expected. GH013" };
        _svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")) { MirrorRetryDelays = NoDelay }, refused, _runner, _reporter);
        var before = ServiceMain();

        var change = Change("rule1", ("c.txt", "c\n"));

        var result = await _svc.SubmitAsync(change);

        Assert.Equal((LandOutcome.Held, "mirror-refused", "not-pushed"), (result.Outcome, result.Reason, result.Mirror));
        Assert.Contains("GH013", result.Detail);
        Assert.Equal(before, ServiceMain());
        Assert.Equal(before, RemoteMain());

        Assert.Equal(LandOutcome.Landed, (await _svc.SubmitAsync(change)).Outcome);   // the same id runs again
        Assert.Equal(ServiceMain(), RemoteMain());
    }

    [Fact]
    public async Task A_landing_main_holds_but_github_does_not_is_never_reported_landed_until_it_is_there()
    {
        var change = Change("old1", ("c.txt", "c\n"));
        await NewService(null).SubmitAsync(change);   // main runs ahead of GitHub, as the old pending landings left it
        var ledger = Path.Combine(_dir.Path, "svc", "ledger.jsonl");   // and their recorded verdicts said "pending"
        var rows = File.ReadAllText(ledger);
        Assert.Contains("\"mirror\":\"none\"", rows);
        File.WriteAllText(ledger, rows.Replace("\"mirror\":\"none\"", "\"mirror\":\"pending\"", StringComparison.Ordinal));
        var mirror = new FlakyMirror(new GitMirror()) { FailPushes = 100, FetchFails = true };
        _svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")) { MirrorRetryDelays = NoDelay }, mirror, _runner, _reporter);

        var down = await _svc.SubmitAsync(change);

        Assert.Equal((LandOutcome.Held, "mirror-unreachable"), (down.Outcome, down.Reason));
        Assert.NotEqual(ServiceMain(), RemoteMain());

        (mirror.FailPushes, mirror.FetchFails) = (0, false);
        var up = await _svc.SubmitAsync(change);

        Assert.Equal((LandOutcome.Landed, "pushed"), (up.Outcome, up.Mirror));
        Assert.Equal(ServiceMain(), RemoteMain());
    }

    [Fact]
    public async Task A_push_that_keeps_racing_while_the_fetch_fails_is_held_and_does_not_loop()
    {
        var mirror = new FlakyMirror(new GitMirror()) { FailPushes = int.MaxValue, FailWith = PushState.Raced, FetchFails = true };
        _svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")) { MirrorRetryDelays = NoDelay }, mirror, _runner, _reporter);

        var result = await _svc.SubmitAsync(Change("race1", ("c.txt", "c\n"))).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal((LandOutcome.Held, "mirror-raced"), (result.Outcome, result.Reason));
    }

    [Theory]
    [InlineData("! [remote rejected] main -> main (non-fast-forward)", PushState.Raced)]
    [InlineData("remote: error: GH013: Repository rule violations found\n - Required status check \"fast-tier\" is expected", PushState.Refused)]
    [InlineData("fatal: unable to access 'https://github.com/x/y/': Could not resolve host: github.com", PushState.Unreachable)]
    [InlineData("error: RPC failed; HTTP 502 curl 22 The requested URL returned error: 502", PushState.Unreachable)]
    [InlineData("fatal: the remote end hung up unexpectedly", PushState.Unreachable)]
    [InlineData("remote: Permission to x/y denied to someone", PushState.Failed)]
    public void Git_refusal_words_map_to_one_push_state(string stderr, PushState expected) =>
        Assert.Equal(expected, GitMirror.Classify(stderr));

    [Fact]
    public async Task Landings_unknown_to_the_store_are_rejected_not_crashed()
    {
        var result = await _svc.SubmitAsync(new LandSubmission(Repo, "ghost", new string('a', 40), [Unit]));

        Assert.Equal("invalid", result.Reason);
    }

    private static async Task<JsonElement> AskAsync(string socket, string line)
    {
        using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await client.ConnectAsync(new UnixDomainSocketEndPoint(socket));
        await client.SendAsync(Encoding.UTF8.GetBytes(line + "\n"));
        using var reader = new StreamReader(new NetworkStream(client), Encoding.UTF8);
        return JsonDocument.Parse(await reader.ReadLineAsync() ?? "{}").RootElement.Clone();
    }

    [Fact]
    public async Task Over_the_socket_two_submissions_both_land_and_asking_again_returns_the_same_verdict()
    {
        var socket = Path.Combine(_dir.Path, "land.sock");
        using var stop = new CancellationTokenSource();
        var server = new LandingSocketServer(_svc, socket).RunAsync(stop.Token);
        while (!File.Exists(socket))
            await Task.Delay(10);
        var one = Change("w1", ("a.txt", "ONE\ntwo\nthree\n"));
        var two = Change("w2", ("b.txt", "alpha\nbeta\nGAMMA\n"));

        var replies = await Task.WhenAll(AskAsync(socket, LandingWire.Submit(one)), AskAsync(socket, LandingWire.Submit(two)));
        var again = await AskAsync(socket, LandingWire.Submit(one));

        Assert.All(replies, r => Assert.Equal("landed", r.GetProperty("outcome").GetString()));
        Assert.Equal(replies[0].GetProperty("commit").GetString(), again.GetProperty("commit").GetString());
        Assert.Equal(ServiceMain(), RemoteMain());
        Assert.Single(_svc.Ledger.Rows("verdict", "w1"));
        Assert.True((await AskAsync(socket, "{\"op\":\"ping\"}")).GetProperty("ok").GetBoolean());
        Assert.False((await AskAsync(socket, "not json")).GetProperty("ok").GetBoolean());
        await stop.CancelAsync();
        await server;
    }

    private static readonly IReadOnlyList<TimeSpan> NoDelay = [TimeSpan.Zero, TimeSpan.Zero];

    private sealed class FlakyMirror(ILandingMirror inner) : ILandingMirror
    {
        public int FailPushes { get; set; }
        public PushState FailWith { get; set; } = PushState.Unreachable;
        public string Message { get; set; } = "network down";
        public bool FetchFails { get; set; }

        public Task<string?> FetchAsync(string repoDir, string branch, CancellationToken ct) =>
            FetchFails ? Task.FromResult<string?>(null) : inner.FetchAsync(repoDir, branch, ct);

        public Task<PushResult> PushAsync(string repoDir, string commit, string branch, CancellationToken ct) =>
            FailPushes-- > 0 ? Task.FromResult(new PushResult(FailWith, Message)) : inner.PushAsync(repoDir, commit, branch, ct);
    }

    private sealed class RecordingReporter : IBaselineReporter
    {
        public List<string> Filed { get; } = [];

        public Task FileAsync(string repo, string check, IReadOnlyList<string> failed, string mainCommit, CancellationToken ct)
        {
            Filed.Add($"{repo}/{check}/{string.Join(',', failed)}");
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Machinery_waits_behind_an_incident_fix_and_ahead_of_ordinary_changes_each_rank_in_the_order_it_came()
    {
        var blocker = new BlockingRunner();
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), blocker);
        var all = new List<Task<LandResult>> { svc.SubmitAsync(Change("running", ("a.txt", "ONE\ntwo\nthree\n"))) };
        await blocker.Started.Task.WaitAsync(TimeSpan.FromSeconds(60));
        LandSubmission Next(string id) => Change(id, (id + ".txt", "x\n"));
        all.Add(svc.SubmitAsync(Next("plain")));
        all.Add(svc.SubmitAsync(Next("machinery-1") with { Machinery = true, Incident = true }));   // the client sets both, for an older service
        all.Add(svc.SubmitAsync(Next("machinery-2") with { Machinery = true }));
        all.Add(svc.SubmitAsync(Next("incident") with { Incident = true }));
        all.Add(svc.SubmitAsync(Next("undo") with { IsRevert = true }));

        var line = string.Join("\n", svc.Queue());
        string[] order = ["running", "incident", "undo", "machinery-1", "machinery-2", "plain"];
        Assert.Equal(order, order.OrderBy(id => line.IndexOf(id, StringComparison.Ordinal)));
        Assert.All(order, id => Assert.Contains(id, line));

        blocker.Release = true;
        Assert.All(await Task.WhenAll(all).WaitAsync(TimeSpan.FromSeconds(60)), r => Assert.Equal(LandOutcome.Landed, r.Outcome));
    }

    [Fact]
    public void Machinery_survives_the_wire_and_the_ledger_and_is_not_counted_as_an_incident()
    {
        var sub = new LandSubmission("o/r", "m1", "abc", [Unit], Incident: true) { Machinery = true };
        using var doc = JsonDocument.Parse(LandingWire.Submit(sub));
        Assert.True(LandingWire.ParseSubmit(doc.RootElement, out _)!.Machinery);
        var row = LandingRows.Fields(sub);
        Assert.Equal("0", row["incident"][0]);
        Assert.Equal("1", row["machinery"][0]);
    }

    [Fact]
    public async Task Cancel_ends_a_running_check_and_a_queued_landing_each_with_a_verdict_and_the_line_moves_on()
    {
        var blocker = new BlockingRunner();
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), blocker);
        var running = svc.SubmitAsync(Change("hang1", ("a.txt", "ONE\ntwo\nthree\n")));
        await blocker.Started.Task.WaitAsync(TimeSpan.FromSeconds(60));
        var queued = svc.SubmitAsync(Change("wait2", ("b.txt", "alpha\nbeta\nGAMMA\n")));
        var third = svc.SubmitAsync(Change("wait3", ("c.txt", "x\n")));

        var lines = svc.Queue();
        Assert.Contains(lines, l => l.StartsWith("running " + Repo + " hang1", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("waiting " + Repo + " wait2", StringComparison.Ordinal));
        Assert.StartsWith("cancelled", svc.Cancel("wait2"));
        Assert.Equal("no such landing in flight", svc.Cancel("nothing"));
        var gone = await queued.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal((LandOutcome.Rejected, "cancelled"), (gone.Outcome, gone.Reason));

        Assert.StartsWith("cancelling", svc.Cancel("hang1"));
        var ended = await running.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal((LandOutcome.Rejected, "cancelled"), (ended.Outcome, ended.Reason));
        Assert.True(blocker.SawCancel, "the runner was told to end the check");
        blocker.Release = true;   // the next landing's check is not blocked
        Assert.Equal(LandOutcome.Landed, (await third.WaitAsync(TimeSpan.FromSeconds(60))).Outcome);
        Assert.Equal("cancelled", svc.Recorded("wait2")!.Reason);
        Assert.Empty(svc.Queue());
    }

    [Fact]
    public async Task A_service_stop_ends_the_running_check_starts_nothing_and_the_next_start_lands_both()
    {
        var blocker = new BlockingRunner();
        var options = new LandingOptions(Path.Combine(_dir.Path, "svc"));
        var svc = new LandingService(options, new GitMirror(), blocker);
        var first = Change("stopped-running", ("a.txt", "ONE\ntwo\nthree\n"));
        var second = Change("stopped-waiting", ("c.txt", "kept\n")) with { Checks = [] };
        var running = svc.SubmitAsync(first);
        await blocker.Started.Task.WaitAsync(TimeSpan.FromSeconds(60));
        var waiting = svc.SubmitAsync(second);

        await svc.StopAsync().WaitAsync(TimeSpan.FromSeconds(60));

        Assert.True(blocker.SawCancel, "nothing a check started outlives the service");
        Assert.False(running.IsCompleted, "a stop is not a verdict: the client asks again and gets the real one");
        Assert.False(waiting.IsCompleted);
        Assert.Null(svc.Recorded("stopped-running"));
        Assert.Null(svc.Recorded("stopped-waiting"));

        var restarted = NewService(new GitMirror());
        Assert.Equal(2, restarted.Recover());
        foreach (var sub in new[] { first, second })     // a client asks again with the same id and waits for the same landing
            Assert.Equal(LandOutcome.Landed, (await restarted.SubmitAsync(sub).WaitAsync(TimeSpan.FromSeconds(60))).Outcome);
    }

    [Fact]
    public async Task A_landing_its_owner_cancelled_stays_cancelled_through_a_service_stop()
    {
        var blocker = new BlockingRunner();
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), blocker);
        var running = svc.SubmitAsync(Change("owner-cancel", ("a.txt", "ONE\ntwo\nthree\n")));
        await blocker.Started.Task.WaitAsync(TimeSpan.FromSeconds(60));

        svc.Cancel("owner-cancel");
        await svc.StopAsync().WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal("cancelled", (await running.WaitAsync(TimeSpan.FromSeconds(60))).Reason);
        Assert.Equal(0, NewService(new GitMirror()).Recover());
    }

    [Fact]
    public async Task A_landing_put_back_after_a_stop_still_runs_its_derive_step()
    {
        var blocker = new BlockingRunner();
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), blocker);
        var sub = Change("derive-kept", ("a.txt", "new source\n")) with { Derive = [new LandingCheck("gen", "derive --base {base}")] };
        _ = svc.SubmitAsync(sub);
        await blocker.Started.Task.WaitAsync(TimeSpan.FromSeconds(60));
        await svc.StopAsync().WaitAsync(TimeSpan.FromSeconds(60));

        var derived = 0;
        _runner.OnDerive = _ => derived++;
        var restarted = NewService(new GitMirror());
        Assert.Equal(1, restarted.Recover());
        await restarted.SubmitAsync(sub).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(1, derived);
    }

    [Fact]
    public async Task A_repositorys_silence_limit_comes_from_its_own_landings_and_there_is_none_before_the_first()
    {
        Assert.Null(_svc.NormalLimit(Repo));
        await _svc.SubmitAsync(Change("first", ("a.txt", "ONE\ntwo\nthree\n")));
        var limit = _svc.NormalLimit(Repo);
        Assert.NotNull(limit);
        Assert.True(limit > TimeSpan.Zero);
        Assert.Null(_svc.NormalLimit("other/repo"));
    }

    [Fact]
    public void One_very_slow_landing_does_not_give_every_later_hang_the_same_time()
    {
        // 2026-12-24: one landing took 67 minutes, and the limit was the slowest landing ever, so a hung check could hold the queue for as long.
        double[] usual = [40, 50, 55, 60, 65, 70, 80, 90];
        var limit = LandingService.UpperFence([.. usual, 4000])!.Value;
        Assert.InRange(limit, 90, 300);
        Assert.Equal(133.75, LandingService.UpperFence([.. usual, 4000])!.Value, 3);   // statistics.quantiles in Python gives the same quartiles
        Assert.Null(LandingService.UpperFence([]));
        Assert.Equal(30, LandingService.UpperFence([10, 30, 20]));   // too few for quartiles: the longest
    }

    [Fact]
    public async Task A_restart_puts_back_every_landing_that_had_no_verdict_and_the_same_id_asked_again_gets_it()
    {
        var sub = Change("survives-restart", ("c.txt", "kept\n"));
        // What the ended server left: its submission row and no verdict (the server wrote the row before it queued the landing).
        new LandingLedger(Path.Combine(_dir.Path, "svc", "ledger.jsonl")).Append("submission", sub.Id, sub.Repo, new Dictionary<string, string[]>
        {
            ["head"] = [sub.Head],
            ["incident"] = ["0"],
            ["revert"] = ["0"],
            ["check_id"] = [Unit.Id],
            ["check_cmd"] = [Unit.Command],
        });

        var restarted = NewService(new GitMirror());
        Assert.Equal(1, restarted.Recover());
        var result = await restarted.SubmitAsync(sub);   // the client asks again: the same landing, not a second one
        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(1, _runner.Calls);
        Assert.Equal(0, NewService(new GitMirror()).Recover());   // it has its verdict now: nothing to put back
    }

    /// <summary>A check that never ends until it is told to: the hung check of chargehand#1274.</summary>
    private sealed class BlockingRunner : ICheckRunner
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool SawCancel { get; private set; }

        public volatile bool Release;

        public async Task<CheckRun> RunAsync(string dir, LandingCheck check, IReadOnlyDictionary<string, string> env, CancellationToken ct)
        {
            Started.TrySetResult();
            while (!Release)
            {
                try
                {
                    await Task.Delay(20, ct);
                }
                catch (OperationCanceledException)
                {
                    SawCancel = true;
                    throw;
                }
            }
            return new CheckRun(true, [], "ok", null, TimeSpan.Zero);
        }
    }

    /// <summary>Throws once on the next clock read, then behaves normally: makes one ledger write fail at a chosen moment.</summary>
    private sealed class ThrowNextClock : TimeProvider
    {
        private int _armed;

        public void Arm() => Volatile.Write(ref _armed, 1);

        public override DateTimeOffset GetUtcNow()
        {
            if (Interlocked.Exchange(ref _armed, 0) == 1)
                throw new IOException("clock failed");
            return DateTimeOffset.UtcNow;
        }
    }

    /// <summary>Arms the clock once the saved copy has taken the landing, so the next ledger write fails after service main moves.</summary>
    private sealed class ArmClockOnPush(ILandingMirror inner, Action arm) : ILandingMirror
    {
        public Task<string?> FetchAsync(string repoDir, string branch, CancellationToken ct) => inner.FetchAsync(repoDir, branch, ct);

        public async Task<PushResult> PushAsync(string repoDir, string commit, string branch, CancellationToken ct)
        {
            var push = await inner.PushAsync(repoDir, commit, branch, ct);
            if (push.State == PushState.Pushed)
                arm();
            return push;
        }

        public Task DeleteAsync(string repoDir, string branch, CancellationToken ct) => inner.DeleteAsync(repoDir, branch, ct);
    }

    /// <summary>Stands in for the repository's test command: red when <see cref="FailWith"/> is set, or when the checkout holds <see cref="RedFile"/> (its lines are the failing ids).</summary>
    private sealed class ScriptedRunner : ICheckRunner
    {
        public int Calls { get; private set; }

        public string[] FailWith { get; set; } = [];

        public string? RedFile { get; set; }

        public int InfraTimes { get; set; }

        /// <summary>The checks that exit non-zero without naming a test, as a broken compiler does.</summary>
        public Func<LandingCheck, bool>? FailUnnamed { get; set; }

        public Exception? ThrowOnce { get; set; }

        public List<string> Commands { get; } = [];

        /// <summary>What a derive command does in the checkout (writes and commits); the runner then reports it passed.</summary>
        public Action<string>? OnDerive { get; set; }

        public List<(string Dir, IReadOnlyDictionary<string, string> Env)> Runs { get; } = [];

        public Task<CheckRun> RunAsync(string dir, LandingCheck check, IReadOnlyDictionary<string, string> env, CancellationToken ct)
        {
            Calls++;
            Runs.Add((dir, env));
            Commands.Add(check.Command);
            if (check.Command.StartsWith("derive", StringComparison.Ordinal) && OnDerive is { } derive)
            {
                derive(dir);
                return Task.FromResult(new CheckRun(true, [], "ok", null, TimeSpan.Zero));
            }
            if (ThrowOnce is { } thrown)
            {
                ThrowOnce = null;
                throw thrown;
            }
            if (InfraTimes > 0)
            {
                InfraTimes--;
                return Task.FromResult(new CheckRun(false, [], "killed", "killed (137)", TimeSpan.Zero));
            }
            if (FailUnnamed?.Invoke(check) == true)
                return Task.FromResult(new CheckRun(false, [], "error: linker not found", null, TimeSpan.Zero));
            string[] failing = RedFile is not null && File.Exists(Path.Combine(dir, RedFile)) ? File.ReadAllLines(Path.Combine(dir, RedFile)) : FailWith;
            return Task.FromResult(new CheckRun(failing.Length == 0, failing, failing.Length == 0 ? "ok" : "FAILED " + failing[0], null, TimeSpan.Zero));
        }
    }
}
