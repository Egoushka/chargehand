using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Tests;

/// <summary>
/// ADR 0023: the worker reads a clone of the caller's repository at the pinned commit, made under worker_root, from a
/// source under the profile's repository roots. ADR 0006: OpenCode's grep reaches any file it is pointed at, so the
/// clone may hold no file its preset denies reading.
/// </summary>
public class CheckoutTests
{
    [Fact]
    public async Task A_tracked_denied_file_is_left_out_of_the_worker_checkout()
    {
        using var root = new TempDir();
        var repo = TrackingDeniedFiles(root.Path);
        var runtime = new ScriptedRuntime(Runs.WorkerReply);

        var r = await Runs.Orchestrator(runtime, root.Path, new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")))
            .RunAsync(Runs.CheapRequest(repo), CancellationToken.None);

        Assert.NotEqual(ResultStatus.Failed, r.Status);
        var directory = Assert.Single(runtime.Created).Directory;
        Assert.False(File.Exists(Path.Combine(directory, "sub", ".env")));
        Assert.False(File.Exists(Path.Combine(directory, "x.env.local")));
        Assert.True(File.Exists(Path.Combine(directory, ".env.example")));
        Assert.True(File.Exists(Path.Combine(directory, "stack", ".env.enc")));   // SOPS ciphertext, as GitOps repos track it
        Assert.Equal("", Runs.Git(directory, "status", "--porcelain"));         // still tracked: a commit never deletes them
        var prompt = Assert.Single(runtime.Prompts);
        Assert.Contains("sub/.env", prompt, StringComparison.Ordinal);
        Assert.Contains("x.env.local", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_driven_checkout_still_refuses_a_tracked_denied_file()
    {
        // A driven session has a shell, and git reads any tracked file whether or not it is in the working tree.
        using var root = new TempDir();
        var repo = TrackingDeniedFiles(root.Path);

        var e = await Assert.ThrowsAsync<ChargehandException>(() =>
            Runs.Orchestrator(new ScriptedRuntime(Runs.WorkerReply), root.Path, new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")))
                .CheckoutForDrivenAsync(repo, "driven", CancellationToken.None));

        Assert.Equal(ErrorCode.CheckoutHasSecrets, e.Code);
        Assert.Contains("sub/.env", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(".env.example", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(".env.enc", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_driven_checkout_takes_a_denied_file_the_profile_declares_public_for_that_repository()
    {
        // A version pin file named *.env holds no secret; the owner says so for that one repository, and the session may start.
        using var root = new TempDir();
        var repo = Runs.GitRepo(root.Path);
        Runs.SetOrigin(repo, "https://example.com/owner/repo.git");
        Directory.CreateDirectory(Path.Combine(repo.Path, "pins"));
        File.WriteAllText(Path.Combine(repo.Path, "pins", "versions.env"), "TOOL_VER=1.2.3");
        repo = Runs.Commit(repo, "pins/versions.env");
        var profile = Runs.Profile(root.Path) with
        {
            PublicFiles = new Dictionary<string, IReadOnlyList<string>> { ["example.com/owner/repo"] = ["pins/versions.env"] },
        };

        var driven = await new Orchestrator(profile, new ScriptedRuntime(Runs.WorkerReply), "2.0.16", Repo.Root,
                new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")), new Dictionary<string, int>())
            .CheckoutForDrivenAsync(repo, "driven", CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(driven.Directory, "pins", "versions.env")));
    }

    [Fact]
    public async Task A_reused_clone_puts_back_public_files_an_earlier_run_left_out()
    {
        // The clone is shared per commit: a run before public_files was set left the files out, and they come back.
        using var root = new TempDir();
        var repo = TrackingDeniedFiles(root.Path);
        Runs.SetOrigin(repo, "https://example.com/owner/repo.git");
        var runtime = new ScriptedRuntime(Runs.WorkerReply);
        await Runs.Orchestrator(runtime, root.Path, new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")))
            .RunAsync(Runs.CheapRequest(repo), CancellationToken.None);
        Assert.False(File.Exists(Path.Combine(Assert.Single(runtime.Created).Directory, "sub", ".env")));
        var profile = Runs.Profile(root.Path) with
        {
            PublicFiles = new Dictionary<string, IReadOnlyList<string>> { ["example.com/owner/repo"] = ["sub/.env", "x.env.local"] },
        };

        var driven = await new Orchestrator(profile, new ScriptedRuntime(Runs.WorkerReply), "2.0.16", Repo.Root,
                new JsonlRunLog(Path.Combine(root.Path, "log2.jsonl")), new Dictionary<string, int>())
            .CheckoutForDrivenAsync(repo, "driven", CancellationToken.None);

        Assert.Equal(Assert.Single(runtime.Created).Directory, driven.Directory);
        Assert.True(File.Exists(Path.Combine(driven.Directory, "sub", ".env")));
        Assert.True(File.Exists(Path.Combine(driven.Directory, "x.env.local")));
    }

    [Fact]
    public async Task Unlisted_denied_files_of_the_same_repository_still_refuse()
    {
        using var root = new TempDir();
        var repo = TrackingDeniedFiles(root.Path);
        Runs.SetOrigin(repo, "https://example.com/owner/repo.git");
        var profile = Runs.Profile(root.Path) with
        {
            PublicFiles = new Dictionary<string, IReadOnlyList<string>> { ["example.com/owner/repo"] = ["sub/*"] },
        };

        var e = await Assert.ThrowsAsync<ChargehandException>(() =>
            new Orchestrator(profile, new ScriptedRuntime(Runs.WorkerReply), "2.0.16", Repo.Root,
                    new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")), new Dictionary<string, int>())
                .CheckoutForDrivenAsync(repo, "driven", CancellationToken.None));

        Assert.Equal(ErrorCode.CheckoutHasSecrets, e.Code);
        Assert.Contains("x.env.local", e.Message);
        Assert.DoesNotContain("sub/.env", e.Message);
    }

    [Fact]
    public async Task Public_files_of_another_repository_do_not_lift_the_refusal()
    {
        using var root = new TempDir();
        var repo = TrackingDeniedFiles(root.Path);
        Runs.SetOrigin(repo, "https://example.com/owner/repo.git");
        var profile = Runs.Profile(root.Path) with
        {
            PublicFiles = new Dictionary<string, IReadOnlyList<string>> { ["example.com/owner/other"] = ["sub/.env", "x.env.local"] },
        };

        var e = await Assert.ThrowsAsync<ChargehandException>(() =>
            new Orchestrator(profile, new ScriptedRuntime(Runs.WorkerReply), "2.0.16", Repo.Root,
                    new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")), new Dictionary<string, int>())
                .CheckoutForDrivenAsync(repo, "driven", CancellationToken.None));

        Assert.Equal(ErrorCode.CheckoutHasSecrets, e.Code);
    }

    [Fact]
    public async Task A_driven_checkout_of_a_repository_named_by_folder_reads_its_remote_from_that_repository()
    {
        // The name is not a path here: it resolves through the repository roots, as the worker checkout does, not against the working directory.
        using var root = new TempDir();
        var repo = Runs.GitRepo(root.Path);
        Runs.SetOrigin(repo, "https://example.com/owner/repo.git");

        var driven = await Runs.Orchestrator(new ScriptedRuntime(Runs.WorkerReply), root.Path, new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")))
            .CheckoutForDrivenAsync(repo with { Path = "repo" }, "driven", CancellationToken.None);

        Assert.Equal("https://example.com/owner/repo.git", driven.RemoteUrl);
        Assert.Equal(repo.Commit, driven.Commit);
    }

    private static RepositoryRef TrackingDeniedFiles(string workerRoot)
    {
        var repo = Runs.GitRepo(workerRoot);
        Directory.CreateDirectory(Path.Combine(repo.Path, "sub"));
        Directory.CreateDirectory(Path.Combine(repo.Path, "stack"));
        foreach (var name in new[] { "sub/.env", "x.env.local", ".env.example", "stack/.env.enc" })
            File.WriteAllText(Path.Combine(repo.Path, name), "TOKEN=[masked:assignment]");
        return Runs.Commit(repo, "sub/.env", "x.env.local", ".env.example", "stack/.env.enc");
    }

    [Fact]
    public async Task Uncommitted_and_ignored_files_never_reach_the_worker()
    {
        using var root = new TempDir();
        var repo = Runs.GitRepo(root.Path);
        File.WriteAllText(Path.Combine(repo.Path, ".gitignore"), ".env*\n");
        File.WriteAllText(Path.Combine(repo.Path, ".env"), "TOKEN=placeholder\n");
        File.WriteAllText(Path.Combine(repo.Path, "README.md"), "edited, not committed\n");
        var runtime = new ScriptedRuntime(Runs.WorkerReply);

        var r = await Runs.Orchestrator(runtime, root.Path, new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")))
            .RunAsync(Runs.CheapRequest(repo), CancellationToken.None);

        Assert.NotEqual(ResultStatus.Failed, r.Status);
        var directory = Assert.Single(runtime.Created).Directory;
        Assert.NotEqual(Path.GetFullPath(repo.Path), directory);
        Assert.False(File.Exists(Path.Combine(directory, ".env")));
        Assert.Equal("hello\n", File.ReadAllText(Path.Combine(directory, "README.md")));
    }

    [Fact]
    public async Task A_second_run_reuses_the_clone()
    {
        using var root = new TempDir();
        var repo = Runs.GitRepo(root.Path);
        var runtime = new ScriptedRuntime(Runs.WorkerReply);
        var orchestrator = Runs.Orchestrator(runtime, root.Path, new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")));

        await orchestrator.RunAsync(Runs.CheapRequest(repo with { Commit = repo.Commit[..7] }), CancellationToken.None);
        await orchestrator.RunAsync(Runs.CheapRequest(repo), CancellationToken.None);

        Assert.Single(runtime.Created.Select(s => s.Directory).Distinct());
        Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(runtime.Created.First().Directory)!));
    }

    [Fact]
    public async Task A_repository_outside_the_roots_is_refused()
    {
        using var root = new TempDir();
        using var elsewhere = new TempDir();
        var repo = Runs.GitRepo(elsewhere.Path);
        var runtime = new ScriptedRuntime(Runs.WorkerReply);

        var r = await Runs.Orchestrator(runtime, root.Path, new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")))
            .RunAsync(Runs.CheapRequest(repo), CancellationToken.None);

        Assert.Equal(ResultStatus.Failed, r.Status);
        Assert.Contains("repository_roots", r.Summary, StringComparison.Ordinal);
        Assert.Empty(runtime.Created);
    }

    [Fact]
    public async Task A_root_of_slash_allows_any_repository()
    {
        using var root = new TempDir();
        using var elsewhere = new TempDir();
        var repo = Runs.GitRepo(elsewhere.Path);
        var runtime = new ScriptedRuntime(Runs.WorkerReply);
        var orchestrator = new Orchestrator(Runs.Profile(root.Path) with { RepositoryRoots = ["/"] }, runtime, "2.0.16", Repo.Root,
            new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")), new Dictionary<string, int>());

        var r = await orchestrator.RunAsync(Runs.CheapRequest(repo), CancellationToken.None);

        Assert.NotEqual(ResultStatus.Failed, r.Status);
        Assert.StartsWith(Path.Combine(root.Path, ".checkouts"), Assert.Single(runtime.Created).Directory, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_checkout_outside_the_worker_root_is_not_allowed()
    {
        using var dir = new TempDir();
        var repo = Runs.GitRepo(dir.Path);
        var runtime = new ScriptedRuntime(Runs.WorkerReply);

        var r = await Runs.Orchestrator(runtime, Path.Combine(dir.Path, "root"), new JsonlRunLog(Path.Combine(dir.Path, "log.jsonl")))
            .RunAsync(Runs.CheapRequest(repo), CancellationToken.None);

        Assert.Equal(ErrorCode.RepositoryNotAllowed, r.Error?.Code);
        Assert.False(r.Error!.Retryable);
        Assert.Contains(Path.Combine(dir.Path, "root"), r.Summary, StringComparison.Ordinal);
        Assert.Contains("repository_roots", r.Error.Action, StringComparison.Ordinal);
        Assert.Empty(runtime.Created);
    }

    [Fact]
    public async Task A_checkout_at_another_commit_is_invalid()
    {
        using var root = new TempDir();
        var repo = Runs.GitRepo(root.Path);

        var r = await Runs.Orchestrator(new ScriptedRuntime(Runs.WorkerReply), root.Path, new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")))
            .RunAsync(Runs.CheapRequest(repo with { Commit = "0000000" }), CancellationToken.None);

        Assert.Equal(ErrorCode.CheckoutInvalid, r.Error?.Code);
        Assert.NotNull(r.Error!.Action);
    }

    [Fact]
    public async Task An_unknown_repository_name_fails_with_the_names_the_server_knows()
    {
        using var root = new TempDir();
        var repo = Runs.GitRepo(root.Path);
        var runtime = new ScriptedRuntime(Runs.WorkerReply);

        var r = await Runs.Orchestrator(runtime, root.Path, new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")))
            .RunAsync(Runs.CheapRequest(repo with { Path = "someone/elsewhere" }), CancellationToken.None);

        Assert.Equal(ErrorCode.CheckoutInvalid, r.Error?.Code);
        Assert.Contains("known: repo", r.Summary, StringComparison.Ordinal);
        Assert.Contains("repositories tool", r.Error!.Action, StringComparison.Ordinal);
        Assert.Empty(runtime.Created);
    }

    [Fact]
    public async Task A_repository_name_whose_origin_is_another_repository_is_refused()
    {
        using var root = new TempDir();
        var repo = Runs.GitRepo(root.Path);
        Runs.SetOrigin(repo, "https://github.com/acme/repo.git");
        var runtime = new ScriptedRuntime(Runs.WorkerReply);

        var r = await Runs.Orchestrator(runtime, root.Path, new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")))
            .RunAsync(Runs.CheapRequest(repo with { Path = "someone/repo" }), CancellationToken.None);

        Assert.Equal(ErrorCode.CheckoutInvalid, r.Error?.Code);
        Assert.Contains("whose origin is acme/repo", r.Summary, StringComparison.Ordinal);
        Assert.Empty(runtime.Created);
    }

    [Theory]
    [InlineData("tests/options.env.test.js")]
    [InlineData("src/config.env.spec.ts")]
    public async Task A_test_source_named_after_an_env_file_is_not_a_secret(string name)
    {
        using var root = new TempDir();
        var repo = Runs.GitRepo(root.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(repo.Path, name))!);
        File.WriteAllText(Path.Combine(repo.Path, name), "test('reads the env', () => {});\n");
        repo = Runs.Commit(repo, name);
        var runtime = new ScriptedRuntime(Runs.WorkerReply);

        var r = await Runs.Orchestrator(runtime, root.Path, new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")))
            .RunAsync(Runs.CheapRequest(repo), CancellationToken.None);

        Assert.NotEqual(ResultStatus.Failed, r.Status);
        Assert.True(File.Exists(Path.Combine(Assert.Single(runtime.Created).Directory, name)));
    }

    [Fact]
    public async Task A_local_env_file_named_like_a_test_source_stays_out_of_the_checkout()
    {
        using var root = new TempDir();
        var repo = Runs.GitRepo(root.Path);
        File.WriteAllText(Path.Combine(repo.Path, ".env.test.local"), "API_KEY=value\n");
        repo = Runs.Commit(repo, ".env.test.local");
        var runtime = new ScriptedRuntime(Runs.WorkerReply);

        var r = await Runs.Orchestrator(runtime, root.Path, new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")))
            .RunAsync(Runs.CheapRequest(repo), CancellationToken.None);

        Assert.NotEqual(ResultStatus.Failed, r.Status);
        Assert.False(File.Exists(Path.Combine(Assert.Single(runtime.Created).Directory, ".env.test.local")));
    }
}
