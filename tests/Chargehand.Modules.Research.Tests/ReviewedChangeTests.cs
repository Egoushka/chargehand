using Chargehand.Modules.Research.Api;

namespace Chargehand.Modules.Research.Tests;

/// <summary>A review is pinned to the commit the caller changed from and gets the change as a diff input. The worker's checkout holds that diff applied, so the changed code is on disk and a file the change adds can be
/// cited. The shared checkout of the base commit is never written.</summary>
public class ReviewedChangeTests
{
    private const string AddsFile = "diff --git a/src/New.cs b/src/New.cs\nnew file mode 100644\nindex 0000000..e69de29\n--- /dev/null\n+++ b/src/New.cs\n@@ -0,0 +1,2 @@\n+class New { }\n+// second\n";

    private const string EditsReadme = "diff --git a/README.md b/README.md\nindex ce01362..94954ab 100644\n--- a/README.md\n+++ b/README.md\n@@ -1 +1 @@\n-hello\n+hello world\n";

    private static Task<ReviewedChange> ApplyAsync(TempRepo repo, string diff) =>
        ReviewedChange.ApplyAsync(repo.Path, repo.Commit, diff, CancellationToken.None);

    [Fact]
    public async Task A_file_the_change_adds_is_in_the_changed_checkout()
    {
        using var root = new TempDir();
        var repo = TestGit.Repo(root.Path);

        var change = await ApplyAsync(repo, AddsFile);

        Assert.NotEqual(repo.Path, change.Directory);
        Assert.Equal(["src/New.cs"], change.Applied);
        Assert.Empty(change.Skipped);
        Assert.Equal("class New { }\n// second\n", File.ReadAllText(Path.Combine(change.Directory, "src", "New.cs")));
    }

    [Fact]
    public async Task A_line_the_change_edits_is_read_as_changed()
    {
        using var root = new TempDir();
        var repo = TestGit.Repo(root.Path);

        var change = await ApplyAsync(repo, EditsReadme);

        Assert.NotEqual(repo.Path, change.Directory);
        Assert.Equal(["README.md"], change.Applied);
        Assert.Equal("hello world\n", File.ReadAllText(Path.Combine(change.Directory, "README.md")));
    }

    [Fact]
    public async Task The_shared_checkout_of_the_base_commit_is_not_written()
    {
        using var root = new TempDir();
        var repo = TestGit.Repo(root.Path);

        var changed = await ApplyAsync(repo, AddsFile);
        var plain = await ApplyAsync(repo, "");

        Assert.NotEqual(changed.Directory, plain.Directory);
        Assert.Equal(repo.Path, plain.Directory);
        Assert.False(File.Exists(Path.Combine(plain.Directory, "src", "New.cs")));
        Assert.False(File.Exists(Path.Combine(repo.Path, "src", "New.cs")));
        Assert.Equal("hello\n", File.ReadAllText(Path.Combine(plain.Directory, "README.md")));
        Assert.Empty(TestGit.Git(repo.Path, "status", "--porcelain"));
    }

    [Fact]
    public async Task A_second_review_of_the_same_diff_reuses_the_changed_checkout()
    {
        using var root = new TempDir();
        var repo = TestGit.Repo(root.Path);

        var first = await ApplyAsync(repo, AddsFile);
        var second = await ApplyAsync(repo, AddsFile);

        Assert.Equal(first.Directory, second.Directory);
        Assert.Equal(first.Commit, second.Commit);
    }

    [Fact]
    public async Task A_change_the_commit_already_holds_is_left_as_it_is()
    {
        using var root = new TempDir();
        var repo = TestGit.Repo(root.Path);
        Directory.CreateDirectory(Path.Combine(repo.Path, "src"));
        File.WriteAllText(Path.Combine(repo.Path, "src", "New.cs"), "class New { }\n// second\n");
        repo = TestGit.Commit(repo, "src/New.cs");

        var change = await ApplyAsync(repo, AddsFile);

        Assert.Equal(repo.Path, change.Directory);
        Assert.Equal(repo.Commit, change.Commit);
        Assert.Equal(["src/New.cs"], change.Applied);
        Assert.Empty(change.Skipped);
    }

    [Fact]
    public async Task The_files_of_a_cut_diff_that_still_apply_are_applied()
    {
        using var root = new TempDir();
        var repo = TestGit.Repo(root.Path);
        var cut = AddsFile + "diff --git a/src/Other.cs b/src/Other.cs\nnew file mode 100644\n--- /dev/null\n+++ b/src/Other.cs\n@@ -0,0 +1,40 @@\n+class Other { }\n\n[diff truncated at 60000 characters]\n";

        var change = await ApplyAsync(repo, cut);

        Assert.NotEqual(repo.Path, change.Directory);
        Assert.Equal(["src/New.cs"], change.Applied);
        Assert.Equal(["src/Other.cs"], change.Skipped);
        Assert.True(File.Exists(Path.Combine(change.Directory, "src", "New.cs")));
        Assert.False(File.Exists(Path.Combine(change.Directory, "src", "Other.cs")));
    }

    [Fact]
    public async Task A_diff_that_does_not_apply_leaves_the_worker_on_the_base_commit()
    {
        using var root = new TempDir();
        var repo = TestGit.Repo(root.Path);

        var change = await ApplyAsync(repo, "diff --git a/README.md b/README.md\n--- a/README.md\n+++ b/README.md\n@@ -1 +1 @@\n-goodbye\n+hello world\n");

        Assert.Equal(repo.Path, change.Directory);
        Assert.Equal(repo.Commit, change.Commit);
        Assert.Empty(change.Applied);
        Assert.Equal(["README.md"], change.Skipped);
        Assert.Null(change.Note);
    }

    [Fact]
    public async Task A_file_header_with_no_hunk_is_not_applied()
    {
        using var root = new TempDir();
        var repo = TestGit.Repo(root.Path);

        var change = await ApplyAsync(repo, "diff --git a/src/Stub.cs b/src/Stub.cs\nnew file mode 100644\n--- /dev/null\n+++ b/src/Stub.cs\n(the full diff is large; see the worktree)\n");

        Assert.Equal(repo.Path, change.Directory);
        Assert.Equal(repo.Commit, change.Commit);
        Assert.Empty(change.Applied);
        Assert.Equal(["src/Stub.cs"], change.Skipped);
        Assert.Null(change.Note);
    }

    [Fact]
    public async Task The_note_says_how_much_of_the_change_is_in_the_checkout()
    {
        using var root = new TempDir();
        var repo = TestGit.Repo(root.Path);
        var cut = AddsFile + "diff --git a/src/Other.cs b/src/Other.cs\nnew file mode 100644\n--- /dev/null\n+++ b/src/Other.cs\n@@ -0,0 +1,40 @@\n+class Other { }\n";

        var change = await ApplyAsync(repo, cut);

        var note = Assert.IsType<string>(change.Note);
        Assert.Contains("1 of 2 files of the diff input are in it", note, StringComparison.Ordinal);
        Assert.Contains("src/Other.cs", note, StringComparison.Ordinal);
    }
}
