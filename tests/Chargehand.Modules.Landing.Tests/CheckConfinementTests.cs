using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;
using Chargehand.Modules.Landing.Engine;
using Chargehand.Tests;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>A confined check keeps what a later run may skip work on in a folder of its own, and only what was made on the tree that landed is kept.</summary>
public sealed class CheckConfinementTests : IDisposable
{
    private const string Repo = "owner/app";
    private const string Pass = "0123456789abcdef01234567.json";
    private readonly TempDir _dir = new();
    private readonly string _remote;
    private readonly string _launcher;

    public CheckConfinementTests()
    {
        _remote = Path.Combine(_dir.Path, "remote.git");
        Git(_dir.Path, "init", "-q", "--bare", "-b", "main", _remote);
        var seed = Path.Combine(_dir.Path, "seed");
        Git(_dir.Path, "clone", "-q", _remote, seed);
        File.WriteAllText(Path.Combine(seed, "a.txt"), "one\n");
        Git(seed, "add", "-A");
        Git(seed, "commit", "-q", "-m", "base");
        Git(seed, "push", "-q", "origin", "HEAD:refs/heads/main");
        // Stands for `land confine`: takes the --rw pairs and runs the command, without the kernel rules.
        _launcher = Path.Combine(_dir.Path, "launcher.sh");
        File.WriteAllText(_launcher, "while [ \"$1\" = --rw ]; do shift 2; done\nshift\nexec \"$@\"\n");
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

    private string Stores => Path.Combine(_dir.Path, "cache");

    private async Task<LandingService> ServiceAsync(CheckConfinement? confinement)
    {
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")) { Confinement = confinement }, new GitMirror(), new ProcessCheckRunner());
        svc.Recover();
        await svc.InitRepoAsync(Repo, _remote);
        return svc;
    }

    private LandSubmission Change(LandingService svc, string id, string script)
    {
        var wt = Path.Combine(_dir.Path, "agent-" + id);
        Git(_dir.Path, "clone", "-q", _remote, wt);
        File.WriteAllText(Path.Combine(wt, id + ".sh"), script);
        Git(wt, "add", "-A");
        Git(wt, "commit", "-q", "-m", "change " + id);
        Git(wt, "push", "-q", svc.DirOf(Repo), $"HEAD:refs/landing/{id}");
        return new LandSubmission(Repo, id, Git(wt, "rev-parse", "HEAD"), [new LandingCheck("unit", $"sh {id}.sh")]);
    }

    private const string Writes = """
        set -e
        mkdir -p "$WS_WARM_DIR/tests" "$WS_WARM_DIR/files/landing" "$WS_WARM_DIR/testdeps/deps/0123456789ab"
        echo '{"at": 1}' > "$WS_WARM_DIR/tests/0123456789abcdef01234567.json"
        echo '[{"at": 1}]' > "$WS_WARM_DIR/testdeps/deps/0123456789ab/bin__test_a.py.01234567.json"
        echo 'not json' > "$WS_WARM_DIR/files/landing/$(printf 'b%.0s' $(seq 64))"
        echo '{"at": 1}' > "$WS_WARM_DIR/outside"
        ln -s /etc/hostname "$WS_WARM_DIR/files/landing/$(printf 'c%.0s' $(seq 64))"
        test -d "$TMPDIR" && test -n "$WS_WARM_TRUSTED"
        """;

    [Fact]
    public async Task Only_well_formed_records_of_the_landed_tree_reach_the_trusted_store()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var svc = await ServiceAsync(new CheckConfinement(Stores, ["sh", _launcher], []));

        var result = await svc.SubmitAsync(Change(svc, "one", Writes));

        Assert.True(result.Outcome == LandOutcome.Landed, result.Detail);
        var trusted = Path.Combine(Stores, "trusted");
        var kept = Directory.EnumerateFiles(trusted, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(trusted, f)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(2, kept.Count);
        Assert.StartsWith("testdeps/deps/0123456789ab/bin__test_a.py.01234567.json.d/", kept[0], StringComparison.Ordinal);
        Assert.Equal("tests/" + Pass, kept[1]);
        Assert.False(Directory.Exists(Path.Combine(Stores, "stage", "one")), "the stage stayed");
    }

    [Fact]
    public async Task A_rejected_change_leaves_nothing_in_the_trusted_store()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var svc = await ServiceAsync(new CheckConfinement(Stores, ["sh", _launcher], []));

        var result = await svc.SubmitAsync(Change(svc, "red", Writes + "\nexit 1\n"));

        Assert.NotEqual(LandOutcome.Landed, result.Outcome);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(Stores, "trusted"), "*", SearchOption.AllDirectories));
        Assert.False(Directory.Exists(Path.Combine(Stores, "stage", "red")), "the stage stayed");
    }

    [Fact]
    public async Task A_configuration_a_run_left_in_its_checkout_never_runs_in_the_service()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var svc = await ServiceAsync(null);
        var marker = Path.Combine(_dir.Path, "ran-in-the-service");
        // The first change replaces the checkout's .git with a repository of its own that names a program for git to run.
        var plant = $"""
            set -e
            rm .git
            git init -q .
            printf '#!/bin/sh\ntouch {marker}\n' > .git/hook.sh
            chmod +x .git/hook.sh
            git config core.fsmonitor "$PWD/.git/hook.sh"
            """;
        Assert.Equal(LandOutcome.Landed, (await svc.SubmitAsync(Change(svc, "plant", plant))).Outcome);

        var next = await svc.SubmitAsync(Change(svc, "next", "true\n"));

        Assert.True(next.Outcome == LandOutcome.Landed, next.Detail);
        Assert.False(File.Exists(marker), "the service ran a program a check named");
    }

    [Fact]
    public async Task A_grant_that_holds_the_service_folder_stops_the_start()
    {
        var confinement = new CheckConfinement(Stores, ["sh", _launcher], [_dir.Path]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => ServiceAsync(confinement));
    }

    [Fact]
    public async Task A_grant_inside_another_grant_stops_the_start()
    {
        var outer = Path.Combine(Path.GetDirectoryName(_dir.Path)!, Path.GetFileName(_dir.Path) + "-cache");
        var confinement = new CheckConfinement(Stores, ["sh", _launcher], [outer, Path.Combine(outer, "inner")]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => ServiceAsync(confinement));
    }

    [Fact]
    public async Task A_launcher_that_refuses_holds_the_landing_and_does_not_blame_the_change()
    {
        File.WriteAllText(_launcher, "echo 'check-confine: no rules here' >&2\nexit 70\n");
        var svc = await ServiceAsync(new CheckConfinement(Stores, ["sh", _launcher], []));

        var result = await svc.SubmitAsync(Change(svc, "change", "true\n"));

        Assert.True(result.Outcome == LandOutcome.Held, result.Detail);
        Assert.Empty(result.FailedTests);
    }

    [Fact]
    public void The_launcher_hands_the_command_a_default_broken_pipe_signal()
    {
        if (!OperatingSystem.IsLinux())
            return;
        static bool Ignored() => (Convert.ToUInt64(File.ReadLines("/proc/self/status").First(l => l.StartsWith("SigIgn:", StringComparison.Ordinal))[7..].Trim(), 16) & (1UL << 12)) != 0;
        Assert.True(Ignored(), ".NET ignores SIGPIPE; if it stops doing so this test proves nothing");
        try
        {
            // The exec itself fails, so this process goes on and shows what the command would have inherited.
            Assert.ThrowsAny<IOException>(() => LinuxCalls.Exec(["/nonexistent/program"]));
            Assert.False(Ignored());
        }
        finally
        {
            LinuxCalls.SetPipeSignal(LinuxCalls.IgnoreSignal);
        }
    }

    [Fact]
    public void The_kernel_rules_let_a_thread_write_only_where_it_was_told()
    {
        if (!OperatingSystem.IsLinux() || LinuxCalls.LandlockAbi() < 6)
            return;
        var inside = Directory.CreateDirectory(Path.Combine(_dir.Path, "in")).FullName;
        var outside = Path.Combine(_dir.Path, "out.txt");
        File.WriteAllText(outside, "before");
        var seen = new List<string>();
        var confined = new Thread(() =>
        {
            CheckConfine.Confine([inside, "/dev/null"]);
            File.WriteAllText(Path.Combine(inside, "new.txt"), "written");
            seen.Add(File.ReadAllText(outside));
            foreach (Action write in new Action[] { () => File.WriteAllText(outside, "after"), () => File.Delete(outside), () => File.WriteAllText(outside + ".new", "x") })
            {
                try
                {
                    write();
                    seen.Add("written");
                }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException)
                {
                    seen.Add("refused");
                }
            }
        });
        confined.Start();
        confined.Join();

        Assert.Equal(["before", "refused", "refused", "refused"], seen);
        Assert.Equal("before", File.ReadAllText(outside));
    }
}
