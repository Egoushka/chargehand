using Chargehand.Modules.Research.Api;
using Chargehand.Modules.Sessions.Api;
using Chargehand.Verification;

namespace Chargehand.Tests;

/// <summary>Goal 0.7 (ADR 0035): which command verifies a change, and running it in the sandbox.</summary>
public class VerifierTests
{
    [Theory]
    [InlineData("App.sln", "dotnet test")]
    [InlineData("App.slnx", "dotnet test")]
    [InlineData("App.csproj", "dotnet test")]
    [InlineData("Cargo.toml", "cargo test")]
    [InlineData("go.mod", "go test ./...")]
    [InlineData("pytest.ini", "python3 -m pytest")]
    [InlineData("tests/test_a.py", "python3 -m unittest")]
    public void The_test_command_is_found_from_the_files_present(string marker, string expected)
    {
        using var dir = new TempDir();
        dir.Write(marker, "");
        var plan = VerifyCommand.Resolve(null, dir.Path);
        Assert.Equal(expected, string.Join(' ', plan!.Argv));
        Assert.Equal("detected", plan.Source);
    }

    [Theory]
    [InlineData("build.gradle", "gradle check --no-daemon")]
    [InlineData("build.gradle.kts", "gradle check --no-daemon")]
    [InlineData("settings.gradle.kts", "gradle check --no-daemon")]
    [InlineData("pom.xml", "mvn -B test")]
    public void A_gradle_or_maven_repository_is_detected_and_check_runs_lint_too(string marker, string expected)
    {
        using var dir = new TempDir();
        dir.Write(marker, "");
        var plan = VerifyCommand.Resolve(null, dir.Path);
        Assert.Equal(expected, string.Join(' ', plan!.Argv));
        Assert.Equal("detected", plan.Source);
    }

    [Fact]
    public void The_gradle_wrapper_is_preferred_over_a_bare_gradle_call()
    {
        using var dir = new TempDir();
        dir.Write("build.gradle.kts", "");
        dir.Write("gradlew", "");
        var plan = VerifyCommand.Resolve(null, dir.Path);
        Assert.Equal(["./gradlew", "check", "--no-daemon"], plan!.Argv);
    }

    /// <summary>ADR 0078: the declared check is the request's (the profile's already merged into it), then <c>scripts/check.sh</c>; nothing is detected.</summary>
    [Theory]
    [InlineData("App.csproj")]
    [InlineData("package.json")]
    [InlineData(".github/workflows/ci.yml")]
    public void The_declared_check_detects_nothing_from_ecosystem_files_or_ci(string marker)
    {
        using var dir = new TempDir();
        dir.Write(marker, marker == "package.json" ? """{"scripts":{"test":"jest"}}""" : "jobs:\n  t:\n    steps:\n      - run: dotnet test\n");
        Assert.Null(VerifyCommand.Declared(null, dir.Path));
    }

    [Fact]
    public void The_declared_check_is_the_request_s_then_scripts_check_sh()
    {
        using var dir = new TempDir();
        dir.Write("scripts/check.sh", "#!/bin/sh\necho ok\n");
        Assert.Equal("declared", VerifyCommand.Declared(null, dir.Path)!.Source);
        Assert.Equal(["sh", "scripts/check.sh"], VerifyCommand.Declared(null, dir.Path)!.Argv);
        Assert.Equal(["make", "test"], VerifyCommand.Declared(["make", "test"], dir.Path)!.Argv);
        Assert.Equal("request", VerifyCommand.Declared(["make", "test"], dir.Path)!.Source);
        Assert.Equal(["sh", "scripts/check.sh"], VerifyCommand.Declared(["true"], dir.Path)!.Argv);
    }

    [Fact]
    public void A_scripts_check_sh_wins_over_a_guessed_ecosystem_command()
    {
        using var dir = new TempDir();
        dir.Write("App.csproj", "");
        dir.Write("scripts/check.sh", "#!/bin/sh\necho ok\n");
        var plan = VerifyCommand.Resolve(null, dir.Path);
        Assert.Equal(["sh", "scripts/check.sh"], plan!.Argv);
        Assert.Equal("detected", plan.Source);
    }

    /// <summary>Debian's sh is dash: `sh scripts/check.sh` on a bash script stopped at `set -o pipefail` before one check ran, and the finished work was dropped.</summary>
    [Theory]
    [InlineData("#!/usr/bin/env bash", "bash")]
    [InlineData("#!/bin/bash", "bash")]
    [InlineData("#!/bin/sh", "sh")]
    [InlineData("# no interpreter line", "sh")]
    public void A_check_script_runs_in_the_shell_its_first_line_names(string first, string shell)
    {
        using var dir = new TempDir();
        dir.Write("scripts/check.sh", first + "\nset -eu\n");
        Assert.Equal([shell, "scripts/check.sh"], VerifyCommand.Resolve(null, dir.Path)!.Argv);
        Assert.Equal([shell, "scripts/check.sh"], VerifyCommand.Declared(null, dir.Path)!.Argv);
    }

    /// <summary>The workflow builds in an earlier step; the verification container runs the test step alone, where --no-build finds no test projects.</summary>
    [Fact]
    public void A_test_step_that_relies_on_an_earlier_build_step_builds_itself()
    {
        using var dir = new TempDir();
        dir.Write(".github/workflows/ci.yml", """
            jobs:
              test:
                steps:
                  - run: dotnet build -c Release --no-restore
                  - run: dotnet test -c Release --no-build --no-restore
            """);
        Assert.Equal(["sh", "-c", "dotnet test -c Release"], VerifyCommand.Resolve(null, dir.Path)!.Argv);
    }

    /// <summary>Issue #911: a bare <c>sh scripts/check.sh</c> runs with no <c>node_modules</c>; a tool it calls through <c>npx</c> then
    /// fetches an unrelated same-named package from the registry instead of running the real one.</summary>
    [Theory]
    [InlineData("package-lock.json", "npm ci && sh scripts/check.sh")]
    [InlineData("pnpm-lock.yaml", "corepack enable && pnpm install --frozen-lockfile && sh scripts/check.sh")]
    [InlineData("yarn.lock", "corepack enable && yarn install --frozen-lockfile && sh scripts/check.sh")]
    [InlineData("bun.lock", "bun install --frozen-lockfile && sh scripts/check.sh")]
    [InlineData("bun.lockb", "bun install --frozen-lockfile && sh scripts/check.sh")]
    public void A_detected_check_script_installs_node_dependencies_first_when_a_lock_file_is_present(string lockFile, string expected)
    {
        using var dir = new TempDir();
        dir.Write("package.json", "{}");
        dir.Write(lockFile, "");
        dir.Write("scripts/check.sh", "#!/bin/sh\nnpx biome ci\n");
        var plan = VerifyCommand.Resolve(null, dir.Path);
        Assert.Equal(["sh", "-c", expected], plan!.Argv);
        Assert.Equal("detected", plan.Source);
    }

    [Fact]
    public void A_detected_check_script_runs_npm_install_with_a_package_json_and_no_lock_file()
    {
        using var dir = new TempDir();
        dir.Write("package.json", "{}");
        dir.Write("scripts/check.sh", "#!/bin/sh\necho ok\n");
        var plan = VerifyCommand.Resolve(null, dir.Path);
        Assert.Equal(["sh", "-c", "npm install && sh scripts/check.sh"], plan!.Argv);
    }

    [Theory]
    [InlineData("package-lock.json", "npm ci && sh scripts/check.sh")]
    [InlineData("pnpm-lock.yaml", "corepack enable && pnpm install --frozen-lockfile && sh scripts/check.sh")]
    [InlineData("yarn.lock", "corepack enable && yarn install --frozen-lockfile && sh scripts/check.sh")]
    [InlineData("bun.lock", "bun install --frozen-lockfile && sh scripts/check.sh")]
    [InlineData("bun.lockb", "bun install --frozen-lockfile && sh scripts/check.sh")]
    [InlineData(null, "npm install && sh scripts/check.sh")]
    public void A_declared_check_script_also_installs_node_dependencies_first(string? lockFile, string expected)
    {
        using var dir = new TempDir();
        dir.Write("package.json", "{}");
        if (lockFile is not null)
            dir.Write(lockFile, "");
        dir.Write("scripts/check.sh", "#!/bin/sh\nnpx biome ci\n");
        var plan = VerifyCommand.Declared(null, dir.Path);
        Assert.Equal(["sh", "-c", expected], plan!.Argv);
        Assert.Equal("declared", plan.Source);
    }

    [Fact]
    public void Package_json_needs_a_test_script_and_pyproject_may_name_pytest()
    {
        using var withScript = new TempDir();
        withScript.Write("package.json", """{"scripts":{"test":"jest"}}""");
        Assert.Equal("npm test", string.Join(' ', VerifyCommand.Resolve(null, withScript.Path)!.Argv));

        using var noScript = new TempDir();
        noScript.Write("package.json", """{"scripts":{"build":"tsc"}}""");
        Assert.Null(VerifyCommand.Resolve(null, noScript.Path));

        using var broken = new TempDir();
        broken.Write("package.json", "{ not json");
        Assert.Null(VerifyCommand.Resolve(null, broken.Path));

        using var pytest = new TempDir();
        pytest.Write("pyproject.toml", "[tool.pytest.ini_options]\n");
        Assert.Equal("python3 -m pytest", string.Join(' ', VerifyCommand.Resolve(null, pytest.Path)!.Argv));
    }

    [Fact]
    public void An_empty_directory_has_no_command_and_the_requests_command_wins()
    {
        using var dir = new TempDir();
        Assert.Null(VerifyCommand.Resolve(null, dir.Path));
        Assert.Null(VerifyCommand.Resolve([], dir.Path));
        dir.Write("go.mod", "");
        var plan = VerifyCommand.Resolve(["make", "check"], dir.Path)!;
        Assert.Equal(["make", "check"], plan.Argv);
        Assert.Equal("request", plan.Source);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("/bin/true")]
    [InlineData(":")]
    [InlineData("")]
    [InlineData("echo")]
    [InlineData("echo all good")]
    public void A_no_op_requested_command_is_refused_and_falls_back_to_detection(string noOp)
    {
        using var dir = new TempDir();
        dir.Write("go.mod", "");
        var plan = VerifyCommand.Resolve([noOp], dir.Path)!;
        Assert.Equal(["go", "test", "./..."], plan.Argv);
        Assert.Equal("detected", plan.Source);
    }

    [Fact]
    public void A_no_op_requested_command_with_nothing_to_detect_leaves_no_plan()
    {
        using var dir = new TempDir();
        Assert.Null(VerifyCommand.Resolve(["true"], dir.Path));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData(":", true)]
    [InlineData("exit 0", true)]
    [InlineData("echo", true)]
    [InlineData("echo all good", true)]
    [InlineData("npm test && echo done", false)]
    [InlineData("dotnet test", false)]
    [InlineData("echo building && pytest", false)]
    public void IsNoOp_catches_true_colon_exit_0_and_a_bare_echo_but_not_a_real_check(string body, bool expected) =>
        Assert.Equal(expected, VerifyCommand.IsNoOp(["sh", "-c", body]));

    [Fact]
    public void A_non_empty_requested_command_still_wins_over_detection()
    {
        using var dir = new TempDir();
        dir.Write("go.mod", "");
        var plan = VerifyCommand.Resolve(["make", "check"], dir.Path)!;
        Assert.Equal(["make", "check"], plan.Argv);
        Assert.Equal("request", plan.Source);
    }

    [Fact]
    public void A_ci_workflow_s_test_step_is_picked_up_when_nothing_else_is_detected()
    {
        using var dir = new TempDir();
        dir.Write(".github/workflows/ci.yml", """
            name: CI
            on: push
            jobs:
              build:
                steps:
                  - uses: actions/checkout@v4
                  - name: Install
                    run: make build
                  - name: Test
                    run: make test
            """);
        var plan = VerifyCommand.Resolve(null, dir.Path)!;
        Assert.Equal(["sh", "-c", "make test"], plan.Argv);
        Assert.Equal("ci", plan.Source);
    }

    [Fact]
    public void A_ci_workflow_s_block_scalar_run_step_is_read_too()
    {
        using var dir = new TempDir();
        dir.Write(".github/workflows/ci.yml", """
            jobs:
              build:
                steps:
                  - name: Test
                    run: |
                      npm ci
                      npm test
            """);
        var plan = VerifyCommand.Resolve(null, dir.Path)!;
        Assert.Equal(["sh", "-c", "set -e\nnpm ci\nnpm test"], plan.Argv);
        Assert.Equal("ci", plan.Source);
    }

    [Fact]
    public async Task A_ci_workflow_s_block_with_a_loop_a_conditional_and_a_comment_runs_as_one_script()
    {
        // Joined with `&&`, a `for … do` line, an `if … then` line or a `#` comment is a syntax error the shell rejects at once (issue #750): a block is a script, not a list of commands.
        using var dir = new TempDir();
        dir.Write(".github/workflows/ci.yml", """
            jobs:
              build:
                steps:
                  - name: Test
                    run: |
                      # every package
                      for p in a b; do
                        if [ "$p" = a ]; then
                          echo "test $p" \
                            >> seen.txt
                        fi
                      done
            """);
        var plan = VerifyCommand.Resolve(null, dir.Path)!;
        Assert.Equal("ci", plan.Source);
        Assert.Equal(["sh", "-c"], plan.Argv.Take(2));
        var outcome = await Sh().RunAsync(plan, dir.Path, TimeSpan.FromSeconds(20), default);
        Assert.True(outcome.Passed, outcome.OutputTail);
        Assert.Equal("test a\n", File.ReadAllText(Path.Combine(dir.Path, "seen.txt")));
    }

    [Fact]
    public void A_ci_workflow_s_merge_or_publish_step_is_never_picked()
    {
        // A step that waits for the check runs and then merges names "check", but running it from the worker (which has network) would merge the pull request (issue #750).
        using var dir = new TempDir();
        dir.Write(".github/workflows/merge.yml", """
            jobs:
              merge:
                steps:
                  - run: |
                      gh pr checks "$PR" --watch
                      gh pr merge "$PR" --squash
              release:
                steps:
                  - run: npm publish
                  - run: git push origin HEAD:release --tags
                  - run: ./scripts/deploy-and-check.sh
            """);
        Assert.Null(VerifyCommand.Resolve(null, dir.Path));

        dir.Write(".github/workflows/test.yml", """
            jobs:
              test:
                steps:
                  - run: make test
            """);
        Assert.Equal(["sh", "-c", "make test"], VerifyCommand.Resolve(null, dir.Path)!.Argv);
    }

    [Fact]
    public void A_scripts_check_sh_wins_over_a_ci_workflow()
    {
        using var dir = new TempDir();
        dir.Write("scripts/check.sh", "#!/bin/sh\necho ok\n");
        dir.Write(".github/workflows/ci.yml", """
            jobs:
              build:
                steps:
                  - run: make test
            """);
        var plan = VerifyCommand.Resolve(null, dir.Path)!;
        Assert.Equal(["sh", "scripts/check.sh"], plan.Argv);
        Assert.Equal("detected", plan.Source);
    }

    [Fact]
    public void A_ci_workflow_with_no_test_looking_step_is_not_used()
    {
        using var dir = new TempDir();
        dir.Write(".github/workflows/ci.yml", """
            jobs:
              build:
                steps:
                  - run: make build
            """);
        Assert.Null(VerifyCommand.Resolve(null, dir.Path));
    }

    private static Verifier Sh() => new(new NoSandbox(), false, []);

    private static VerifyPlan Script(string body) => new(["/bin/sh", "-c", body], "request");

    [Fact]
    public async Task A_command_that_exits_zero_passes_and_reports_its_output()
    {
        using var dir = new TempDir();
        var outcome = await Sh().RunAsync(Script("echo green"), dir.Path, TimeSpan.FromSeconds(20), default);
        Assert.True(outcome.Passed);
        Assert.Contains("green", outcome.OutputTail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_command_that_exits_non_zero_fails_with_its_code()
    {
        using var dir = new TempDir();
        var outcome = await Sh().RunAsync(Script("echo red >&2; exit 3"), dir.Path, TimeSpan.FromSeconds(20), default);
        Assert.False(outcome.Passed);
        Assert.Equal(3, outcome.ExitCode);
        Assert.Contains("red", outcome.OutputTail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_hanging_command_is_killed_at_the_timeout()
    {
        using var dir = new TempDir();
        var outcome = await Sh().RunAsync(Script("sleep 30"), dir.Path, TimeSpan.FromSeconds(1), default);
        Assert.True(outcome.TimedOut);
        Assert.False(outcome.Passed);
        Assert.True(outcome.Duration < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Output_is_tailed_to_8_KiB_and_keeps_the_end()
    {
        using var dir = new TempDir();
        var outcome = await Sh().RunAsync(Script("i=0; while [ $i -lt 3000 ]; do echo line-$i-xxxxxxxxxx; i=$((i+1)); done; echo THE-END"), dir.Path, TimeSpan.FromSeconds(30), default);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(outcome.OutputTail) <= 8192);
        Assert.EndsWith("THE-END", outcome.OutputTail.TrimEnd(), StringComparison.Ordinal);
        Assert.DoesNotContain("line-0-", outcome.OutputTail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_command_runs_in_the_given_directory_and_reports_the_sandbox()
    {
        using var dir = new TempDir();
        dir.Write("marker.txt", "here");
        var verifier = Sh();
        var outcome = await verifier.RunAsync(Script("cat marker.txt"), dir.Path, TimeSpan.FromSeconds(20), default);
        Assert.Contains("here", outcome.OutputTail, StringComparison.Ordinal);
        Assert.Equal("none", verifier.SandboxKind);
        Assert.False(verifier.Network);
    }

    /// <summary>Issue #911: even with the install step in place, npx should refuse rather than silently fetch an unrelated
    /// same-named package for a tool call the script forgot to vet.</summary>
    [Fact]
    public async Task Verification_refuses_an_npx_auto_install()
    {
        using var dir = new TempDir();
        var outcome = await Sh().RunAsync(Script("echo \"npm_config_yes=$npm_config_yes\""), dir.Path, TimeSpan.FromSeconds(20), default);
        Assert.Contains("npm_config_yes=false", outcome.OutputTail, StringComparison.Ordinal);
    }
}
