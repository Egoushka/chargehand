using Chargehand.Modules.Landing.Api;
using Chargehand.Modules.Landing.Engine;

namespace Chargehand.Modules.Landing.Tests;

public sealed partial class LandingServiceTests
{
    /// <summary>The check fails on main too, and stops there when it is allowed to: what it left out must run before that failure is excused.</summary>
    [Theory]
    [InlineData("fine.txt", LandOutcome.Landed)]
    [InlineData("broken.txt", LandOutcome.Rejected)]
    public async Task An_excused_failure_never_lands_with_tests_that_did_not_run(string file, LandOutcome expected)
    {
        const string Check = "sh -c 'echo \"=== test_old.py\"; if [ -n \"$LAND_STOP_EARLY\" ]; then echo \"stopped early: a failure stands, so 1 test file(s) did not run: test_new.py\"; "
            + "elif [ -f broken.txt ]; then echo \"=== test_new.py\"; fi; exit 1'";
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), new ProcessCheckRunner());

        var result = await svc.SubmitAsync(Change("stops", (file, "1")) with { Checks = [new("unit", Check)] }).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(expected, result.Outcome);
        if (expected == LandOutcome.Rejected)
            Assert.Equal(["test_new.py"], result.FailedTests);   // main's own failure is not among them
        else
            Assert.Equal(["test_old.py"], result.Excluded);
    }

    [Fact]
    public async Task A_check_that_stopped_at_the_changes_own_failure_is_red_at_once_and_leaves_no_verdict()
    {
        const string Check = "sh -c 'if [ -f mine.txt ]; then echo \"=== test_mine.py\"; [ -n \"$LAND_STOP_EARLY\" ] && echo \"stopped early: a failure stands, so 1 test file(s) did not run: test_b.py\"; exit 1; fi'";
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), new ProcessCheckRunner());

        var result = await svc.SubmitAsync(Change("own", ("mine.txt", "1")) with { Checks = [new("unit", Check)] }).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal((LandOutcome.Rejected, "red"), (result.Outcome, result.Reason));
        Assert.Equal(["test_mine.py"], result.FailedTests);
        Assert.DoesNotContain("\"passed\":\"false\"", await File.ReadAllTextAsync(Path.Combine(_dir.Path, "svc", "verdicts.jsonl")));
    }

    [Fact]
    public async Task A_pass_keeps_the_commit_its_tests_were_picked_against()
    {
        var root = Path.Combine(_dir.Path, "svc");
        var svc = new LandingService(new LandingOptions(root), new GitMirror(), new ProcessCheckRunner());
        await svc.SubmitAsync(Change("based", ("a.txt", "1")) with { Checks = [new("unit", "sh -c 'echo \"$LAND_BASE\" > \"" + _dir.Path + "/base\"'")] }).WaitAsync(TimeSpan.FromSeconds(60));

        var said = (await File.ReadAllTextAsync(Path.Combine(_dir.Path, "base"))).Trim();
        Assert.Contains($"\"base\":\"{said}\"", await File.ReadAllTextAsync(Path.Combine(root, "verdicts.jsonl")));
    }

    [Theory]
    [InlineData("ws test counts: selected=5 reused=2 run=3\n3 of 3 test files pass\n", "counted 5 2 3")]
    [InlineData("ws test counts: selected=6 reused=6 run=0\nwarm: this exact tree passed before\n", "counted 6 6 0")]
    [InlineData("cached 4 of 9 test files from the store\n9 of 9 test files pass, 2 known red\n", "counted 9 4 5")]
    [InlineData("7 of 7 test files pass\n", "counted 7 0 7")]
    [InlineData("ws test counts: selected=0 reused=0 run=0\nloadscope: no systemd-run here\ncached 1019 of 1027 test files from the store\nws test counts: selected=1027 reused=1019 run=8\n", "counted 1027 1019 8")]
    [InlineData("warm: this exact tree passed before\n", "warm-tree unknown unknown unknown")]
    [InlineData("all good\n", "unknown unknown unknown unknown")]
    public async Task A_passing_check_is_recorded_with_the_files_it_selected_reused_and_ran(string output, string expected)
    {
        // Filler after the lines: they are read from the whole output, not from the tail that is kept.
        var report = output + string.Concat(Enumerable.Repeat("filler\n", 60)) + "load-gate: admitted after 12s, 4 workers (quiet)\nthe end\n";
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), new ProcessCheckRunner());
        var change = Change("numbers", ("report.txt", report)) with { Checks = [new("unit", "cat report.txt")] };

        Assert.Equal(LandOutcome.Landed, (await svc.SubmitAsync(change).WaitAsync(TimeSpan.FromSeconds(60))).Outcome);

        var row = Assert.Single(CheckRows(svc, "numbers"));
        Assert.Equal(expected, $"{row["files"][0]} {row["selected"][0]} {row["reused"][0]} {row["run"][0]}");
        Assert.Equal(("unit", "run", "0", "1", "12"), (row["check"][0], row["source"][0], row["ahead"][0], row["passed"][0], row["gate_s"][0]));
        Assert.EndsWith("the end", row["tail"][0], StringComparison.Ordinal);
        Assert.InRange(row["tail"][0].Length, 1, 2000);
        Assert.True(double.Parse(row["run_s"][0], System.Globalization.CultureInfo.InvariantCulture) >= 0);
    }

    [Fact]
    public async Task AGreenCheckKeepsItsCountsSkipLinesAndBuild()
    {
        const string Counts = "Passed!  - Failed:     0, Passed:    12, Skipped:     2, Total:    14, Duration: 1 s - A.Tests.dll (net10.0)";
        string[] skips = ["  Skipped A.Tests.NeedsBwrap [1 ms]", "[xUnit.net 00:00:00.50]     A.Tests.NeedsCurl [SKIP]", "skip   0.1s  bin/test_mac.py  all 3 tests skipped",
            "check: SKIPPED the console smoke test"];
        var output = string.Join('\n', skips) + "\n" + Counts + "\nSkipped: 0\n" + string.Concat(Enumerable.Repeat("filler\n", 60));
        // The check inherits the service's environment: the build id is the one value of it the record keeps.
        var was = Environment.GetEnvironmentVariable("WHEELHOUSE_BUILD");
        Environment.SetEnvironmentVariable("WHEELHOUSE_BUILD", "build-42");
        try
        {
            var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), new ProcessCheckRunner());
            var change = Change("kept", ("report.txt", output)) with { Checks = [new("unit", "cat report.txt")] };

            Assert.Equal(LandOutcome.Landed, (await svc.SubmitAsync(change).WaitAsync(TimeSpan.FromSeconds(60))).Outcome);

            var row = Assert.Single(CheckRows(svc, "kept"));
            Assert.Equal([Counts], row["counts"]);
            Assert.Equal(skips.Select(s => s.Trim()), row["skips"]);
            Assert.Equal(["build-42"], row["build"]);
            var report = svc.Report("kept")!;
            foreach (var said in skips.Select(s => s.Trim()).Append(Counts).Append("build=build-42"))
                Assert.Contains(said, report, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("WHEELHOUSE_BUILD", was);
        }
    }

    [Theory]
    [InlineData("ws test counts: selected=5 reused=2 run=3\n", true)]
    [InlineData("ws test counts: selected=6 reused=6 run=0\n", true)]
    [InlineData("7 of 7 test files pass\n", true)]
    [InlineData("ws test counts: selected=4 reused=0 run=4\nws test counts: selected=0 reused=0 run=0\n", true)]
    [InlineData("ws test counts: selected=0 reused=0 run=0\n", false)]
    [InlineData("ws test --changed: no test file is affected by this branch\n", false)]
    [InlineData("No test files found, exiting with code 0\n", false)]
    [InlineData("all good\n", null)]
    [InlineData("warm: this exact tree passed before\n", null)]
    public async Task A_landing_says_whether_its_checks_had_a_test_to_run(string output, bool? expected)
    {
        var root = Path.Combine(_dir.Path, "svc");
        var svc = new LandingService(new LandingOptions(root), new GitMirror(), new ProcessCheckRunner());
        var change = Change("says", ("report.txt", output)) with { Checks = [new("unit", "cat report.txt")] };

        var result = await svc.SubmitAsync(change).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal((LandOutcome.Landed, 1, expected), (result.Outcome, result.TestRuns, result.TestsRan));
        Assert.Equal(expected, LandingRows.Result("says", LandingRows.Fields(result)).TestsRan);
        using var wire = System.Text.Json.JsonDocument.Parse(LandingWire.Result(result));
        Assert.Equal(expected, wire.RootElement.TryGetProperty("tests_ran", out var said) ? said.GetBoolean() : null);
        var tree = Git(svc.DirOf(Repo), "rev-parse", result.Commit + "^{tree}");
        Assert.Equal(expected, new VerdictStore(Path.Combine(root, "verdicts.jsonl")).Get(Repo, tree, change.Checks[0])!.TestsRan);     // read back after a restart
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task A_verdict_reused_for_the_same_tree_keeps_whether_a_test_ran(bool? recorded)
    {
        var change = Change("reused", ("reused.txt", "r\n"));
        var tree = Git(_svc.DirOf(Repo), "rev-parse", change.Head + "^{tree}");
        _svc.Verdicts.Record(Repo, tree, Unit, passed: true, [], recorded);

        var result = await _svc.SubmitAsync(change);

        Assert.Equal((LandOutcome.Landed, 0, recorded), (result.Outcome, result.TestRuns, result.TestsRan));
    }

    [Fact]
    public async Task One_check_that_does_not_say_leaves_a_landing_without_tests_not_known()
    {
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), new ProcessCheckRunner());
        var none = new LandingCheck("none", "echo 'ws test counts: selected=0 reused=0 run=0'");

        var mixed = await svc.SubmitAsync(Change("mixed", ("m.txt", "m\n")) with { Checks = [none, new("silent", "true")] }).WaitAsync(TimeSpan.FromSeconds(60));
        var bare = await svc.SubmitAsync(Change("bare", ("b.txt", "b\n")) with { Checks = [] }).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Null(mixed.TestsRan);
        Assert.False(bare.TestsRan);
    }

    [Fact]
    public async Task A_red_main_leaves_one_board_item_with_a_check_for_the_next_tail_to_send()
    {
        var reporter = new KeptBoardReporter(_dir.Path);
        await reporter.FileAsync(Repo, "fast-tier", ["tests/it's.py", "b.py"], new string('a', 40), CancellationToken.None);
        await reporter.FileAsync(Repo, "fast-tier", ["tests/it's.py", "b.py"], new string('b', 40), CancellationToken.None);

        var file = Assert.Single(Directory.GetFiles(Path.Combine(_dir.Path, "notices")));
        Assert.EndsWith(".json", file, StringComparison.Ordinal);
        using var doc = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(file));
        var cmd = doc.RootElement.GetProperty("cmd").EnumerateArray().Select(x => x.GetString()!).ToList();
        Assert.Equal(["wh", "board", "add"], cmd.Take(3));
        Assert.Equal($"on-main::ws land main-passes '{Repo}' 'tests/it'\\''s.py' 'b.py'", cmd[cmd.IndexOf("--check") + 1]);
        Assert.InRange(doc.RootElement.GetProperty("at").GetDouble(), DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 60);
    }

    [Theory]
    [InlineData("FAIL  21.2s  test_a.py  FAILED (failures=1)\n\n=== test_a.py\nFAIL: test_x (__main__.Units.test_x)\n----\nFAILED (failures=1)\n98 of 99 test files pass\n", "__main__.Units.test_x test_a.py")]
    [InlineData("=== test_a.py [2/3]\nERROR: test_y (__main__.Units.test_y)\nFAILED (errors=1)\n", "__main__.Units.test_y test_a.py")]
    [InlineData("FAILED tests/test_a.py::test_x - AssertionError\n", "tests/test_a.py::test_x")]
    [InlineData("\u2716 a page opens (12.5ms)\n\u2716 failing tests:\n", "a page opens")]
    [InlineData("PASS tests/scripts/test-a.sh\nFAIL tests/scripts/test-b.sh\n", "tests/scripts/test-b.sh")]
    [InlineData("FAILED (failures=1)\n", "")]
    [InlineData("FAIL shellcheck\nFAIL cost tests/a.sh  (50 CPU seconds, limit 40)\n\n8 passed, 2 failed, 1 skipped\n", "check cost tests/a.sh check shellcheck")]
    [InlineData("FAIL shellcheck\n", "")]
    [InlineData("FAIL a case of the script\nFAIL tests/b.sh\n\n8 passed, 1 failed, 1 skipped\n", "tests/b.sh")]
    public void A_failed_check_names_tests_and_never_a_count_or_a_heading(string output, string expected) =>
        Assert.Equal(expected, string.Join(' ', ProcessCheckRunner.FailedIds(output)));

    [Fact]
    public async Task A_change_that_breaks_one_test_is_rejected_while_another_one_is_red_on_main()
    {
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), new ProcessCheckRunner());
        // Both runs end in the same "FAILED (failures=1)"; only the named test tells them apart.
        var check = new LandingCheck("unit", "sh -c 'n=red_on_main; [ -f broken.txt ] && n=broken_by_the_change; printf \"FAIL: $n (t.T.$n)\\nFAILED (failures=1)\\n\"; exit 1'");

        var result = await svc.SubmitAsync(Change("breaks", ("broken.txt", "x\n")) with { Checks = [check] }).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal((LandOutcome.Rejected, "red"), (result.Outcome, result.Reason));
        Assert.Equal(["t.T.broken_by_the_change"], result.FailedTests);
    }

    /// <summary>A runner in the words of homelab's tests/run.sh: main always fails shellcheck for old.sh, and <paramref name="more"/> says what a change adds.</summary>
    private static LandingCheck Lint(string more) =>
        new("unit", $"sh -c 'n=1; [ -f moved.txt ] && n=7; echo \"In old.sh line $n:\"; echo \"SC2016 (info)\"; {more} echo \"FAIL shellcheck\"; echo \"PASS policy\"; echo; echo \"9 passed, 1 failed, 0 skipped\"; exit 1'");

    [Fact]
    public async Task An_unrelated_change_lands_while_main_is_red_for_a_check_with_no_test_file()
    {
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), new ProcessCheckRunner());

        // homelab main failed shellcheck from 21:31Z to 21:40Z on 2026-12-25. The old finding moves to another line here; it is still main's.
        var result = await svc.SubmitAsync(Change("unrelated", ("moved.txt", "x\n")) with { Checks = [Lint("")] }).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(["check shellcheck"], result.Excluded);
    }

    [Theory]
    [InlineData("[ -f new.sh ] && echo \"In new.sh line 3:\" && echo \"SC2015 (info)\";", "2 line(s) that main does not have")]
    [InlineData("[ -f new.sh ] && echo \"SC2016 (info)\";", "1 line(s) that main does not have")]   // one more of a finding main has
    public async Task A_finding_the_change_adds_is_its_own_while_main_is_red_for_the_same_check(string more, string why)
    {
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), new ProcessCheckRunner());

        var result = await svc.SubmitAsync(Change("adds", ("new.sh", "x\n")) with { Checks = [Lint(more)] }).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal((LandOutcome.Rejected, "red"), (result.Outcome, result.Reason));
        Assert.Equal(["check shellcheck"], result.FailedTests);
        Assert.Contains(why, result.Detail, StringComparison.Ordinal);
    }

    /// <summary>main is red on t_old. The check runs on main only what LAND_FAILED names, and writes down what it was given.</summary>
    [Theory]
    [InlineData("", "t_old")]
    [InlineData("echo \"FAILED t_new\";", "t_new t_old")]
    public async Task The_run_on_main_is_told_which_names_failed(string more, string told)
    {
        var log = Path.Combine(_dir.Path, "told.log");
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), new ProcessCheckRunner());
        var check = new LandingCheck("unit", $"sh -c 'if [ -f c.txt ]; then echo \"FAILED t_old\"; {more} exit 1; fi; echo $LAND_FAILED >> {log}; echo \"only LAND_FAILED ran: 1\"; case \"$LAND_FAILED\" in *t_old*) echo \"FAILED t_old\"; exit 1;; esac'");

        var result = await svc.SubmitAsync(Change("named", ("c.txt", "c\n")) with { Checks = [check] }).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(more.Length == 0 ? LandOutcome.Landed : LandOutcome.Rejected, result.Outcome);
        Assert.Equal(more.Length == 0 ? [] : ["t_new"], result.FailedTests);
        Assert.Equal([told], File.ReadAllLines(log));
    }

    /// <summary>The run that stopped early names one failure, the whole run two, both red on main. What main said about the one serves for the two only when
    /// main ran everything.</summary>
    [Theory]
    [InlineData("echo \"only LAND_FAILED ran: 1\"; for n in $LAND_FAILED; do echo \"FAILED $n\"; done;", new[] { "t_a", "t_a t_b" })]
    [InlineData("echo \"FAILED t_a\"; echo \"FAILED t_b\";", new[] { "t_a" })]
    public async Task What_main_said_about_some_names_does_not_answer_for_others(string onMain, string[] told)
    {
        var log = Path.Combine(_dir.Path, "told.log");
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), new ProcessCheckRunner());
        var check = new LandingCheck("unit", "sh -c 'if [ -f c.txt ]; then echo \"FAILED t_a\"; if [ -n \"$LAND_STOP_EARLY\" ]; then echo \"stopped early: a failure stands, so 1 test file(s) did not run: test_b.py\"; exit 1; fi; "
            + $"echo \"FAILED t_b\"; exit 1; fi; echo $LAND_FAILED >> {log}; {onMain} exit 1'");

        var result = await svc.SubmitAsync(Change("two", ("c.txt", "c\n")) with { Checks = [check] }).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(told, File.ReadAllLines(log));
    }

    /// <summary>A landing of this repo runs these tests inside a check: what the service told that check is not for the checks the tests start.</summary>
    [Fact]
    public async Task A_check_hears_only_what_this_service_tells_it()
    {
        var log = Path.Combine(_dir.Path, "heard.log");
        var check = new LandingCheck("unit", $"sh -c 'echo \"[$LAND_STOP_EARLY][$LAND_FAILED]\" >> {log}'");
        foreach (var name in new[] { "LAND_STOP_EARLY", "LAND_FAILED" })
            Environment.SetEnvironmentVariable(name, "outer");
        try
        {
            await new ProcessCheckRunner().RunAsync(_dir.Path, check, new Dictionary<string, string>(), CancellationToken.None);
            await new ProcessCheckRunner().RunAsync(_dir.Path, check, new Dictionary<string, string> { ["LAND_FAILED"] = "t_a" }, CancellationToken.None);
        }
        finally
        {
            foreach (var name in new[] { "LAND_STOP_EARLY", "LAND_FAILED" })
                Environment.SetEnvironmentVariable(name, null);
        }

        Assert.Equal(["[][]", "[][t_a]"], File.ReadAllLines(log));
    }

    [Fact]
    public void Failed_names_are_passed_whole_or_not_at_all()
    {
        Assert.Equal("check policy\nt_a", CheckSet.OnlyFailed(["t_a", "check policy | one", "check policy | two"]));
        Assert.Null(CheckSet.OnlyFailed([]));
        Assert.Null(CheckSet.OnlyFailed(["t_a", new string('x', 128 * 1024)]));
    }

    /// <summary>homelab's policy check: `ok` rows on stdout, and a stale render reported on stderr, after the runner's summary.</summary>
    [Theory]
    [InlineData("", true)]
    [InlineData("[ -f new.sh ] && echo \"events render is stale\" >&2;", false)]
    public async Task What_a_check_says_on_stderr_is_a_finding_too(string more, bool lands)
    {
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), new ProcessCheckRunner());
        const string Warn = "for i in $(ls); do echo \"time=$(date +%FT%T.%NZ) level=WARN msg=\\\"yq: merge anchors\\\"\" >&2; done;";   // one line more with the change's new file, and never the same time
        var check = new LandingCheck("unit", $"sh -c 'echo \"load-gate: admitted after $$s\" >&2; echo \"ok  ports\"; echo \"$(date +%FT%T.%NZ) ghgate render is stale\" >&2; {Warn} {more} echo \"FAIL policy\"; echo; echo \"9 passed, 1 failed, 0 skipped\"; exit 1'");

        var result = await svc.SubmitAsync(Change("render", ("new.sh", "x\n")) with { Checks = [check] }).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(lands ? LandOutcome.Landed : LandOutcome.Rejected, result.Outcome);
        if (!lands)
            Assert.Contains("events render is stale", result.Detail, StringComparison.Ordinal);
    }

    /// <summary>A count line on stderr is a tool's own: it neither hides what stderr said before it nor says how many checks failed.</summary>
    [Fact]
    public void The_runners_summary_is_the_one_on_stdout()
    {
        const string Out = "ok  ports\nFAIL policy\n\n9 passed, 1 failed, 0 skipped\n";

        var ids = ProcessCheckRunner.FailedIds(Out + "\nrender of 12a is stale\n3 passed, 0 failed, 0 skipped\nlevel=ERROR msg=x\n", Out.Length);

        Assert.Equal(["check policy | after the summary: # passed, # failed, # skipped", "check policy | after the summary: level=ERROR msg=x",
            "check policy | after the summary: render of #a is stale", "check policy | ok  ports"], ids);
    }

    [Theory]
    [InlineData("echo \"In new.sh line 3:\"; echo \"FAIL shellcheck\";", "that main does not have")]
    [InlineData("echo \"FAIL shellcheck\";", "nobody can tell")]
    public async Task A_change_that_breaks_shellcheck_is_rejected_by_that_name_while_a_test_is_red_on_main(string breaks, string why)
    {
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), new ProcessCheckRunner());
        var check = new LandingCheck("unit", $"sh -c 'n=1; echo \"FAIL tests/old.sh\"; if [ -f new.sh ]; then n=2; {breaks} fi; echo; echo \"8 passed, $n failed, 0 skipped\"; exit 1'");

        var result = await svc.SubmitAsync(Change("lint", ("new.sh", "x\n")) with { Checks = [check] }).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal((LandOutcome.Rejected, "red"), (result.Outcome, result.Reason));
        Assert.Equal(["check shellcheck"], result.FailedTests);
        Assert.Contains(why, result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_kept_tail_of_a_passing_check_holds_no_key_and_no_listed_value()
    {
        const string Listed = "made-up-listed-value";
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc"), Literals: [Listed]), new GitMirror(), new ProcessCheckRunner());
        // Put together by the shell, so neither value is in the change itself, which the scan would refuse.
        var change = Change("tail", ("t.txt", "t\n")) with { Checks = [new("unit", "printf 'key AKIA%s\\n' IOSFODNN7EXAMPLE; printf '%s-listed-value\\n' made-up")] };

        Assert.Equal(LandOutcome.Landed, (await svc.SubmitAsync(change).WaitAsync(TimeSpan.FromSeconds(60))).Outcome);

        var tail = Assert.Single(CheckRows(svc, "tail"))["tail"][0];
        Assert.Contains("key ", tail, StringComparison.Ordinal);
        Assert.DoesNotContain("IOSFODNN7EXAMPLE", tail, StringComparison.Ordinal);
        Assert.DoesNotContain(Listed, tail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_check_that_waited_records_how_long_and_behind_which_landing()
    {
        var gate = new GateRunner("holds");
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), gate);
        var holds = svc.SubmitAsync(Named("holds", "holds.txt"));
        await gate.StartedAsync("holds");
        var waits = svc.SubmitAsync(Named("waits", "waits.txt"));
        await Task.WhenAny(waits, Task.Delay(TimeSpan.FromSeconds(1.2)));
        gate.Release("holds");
        await Task.WhenAll(holds, waits).WaitAsync(TimeSpan.FromSeconds(60));

        var first = Assert.Single(CheckRows(svc, "holds"));
        var row = Assert.Single(CheckRows(svc, "waits"));
        Assert.Equal([""], first["behind"]);
        Assert.Equal(["holds"], row["behind"]);
        Assert.Equal("0", row["restarts"][0]);
        Assert.True(Seconds(row, "queue_s") >= 1, "the turn came after the one in front");
        Assert.True(Seconds(row, "wait_s") >= Seconds(row, "queue_s"), "the check began after the turn");
        Assert.True(Seconds(row, "prepare_s") >= 0);
    }

    private static double Seconds(Dictionary<string, string[]> row, string field) => double.Parse(row[field][0], System.Globalization.CultureInfo.InvariantCulture);

    private static List<Dictionary<string, string[]>> CheckRows(LandingService svc, string id) =>
        [.. svc.Ledger.Rows("stage", id).Where(r => r["what"][0] == "check")];
}
