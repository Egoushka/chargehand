using Chargehand.Modules.Research.Api;

namespace Chargehand.Modules.Research.Tests;

/// <summary>Callers name a repository as they know it; a name that is not a checkout on the server resolves through the server's roots, and a miss lists the known names.</summary>
public class RepositoryNamesTests
{
    [Theory]
    [InlineData("Egoushka/chargehand")]
    [InlineData("https://github.com/Egoushka/chargehand")]
    [InlineData("https://github.com/Egoushka/chargehand.git")]
    [InlineData("git@github.com:Egoushka/chargehand.git")]
    public async Task An_owner_name_or_GitHub_url_resolves_through_the_intake_map(string given)
    {
        using var root = new TempDir();
        var repo = TestGit.Repo(root.Path);
        var known = RepositoryNames.List([root.Path], forgePaths: new Dictionary<string, string> { ["Egoushka/chargehand"] = repo.Path });

        var resolved = await RepositoryNames.ResolveAsync(given, known, CancellationToken.None);

        Assert.Equal(repo.Path, resolved.Path);
        Assert.Null(resolved.Refusal);
    }

    [Theory]
    [InlineData("repo")]
    [InlineData("personal/repo")]
    [InlineData("/workspace/repo")]
    [InlineData("repo/.git")]
    public async Task A_folder_name_resolves_to_the_checkout_under_the_roots(string given)
    {
        using var root = new TempDir();
        var repo = TestGit.Repo(root.Path);

        var resolved = await RepositoryNames.ResolveAsync(given, RepositoryNames.List([root.Path]), CancellationToken.None);

        Assert.Equal(repo.Path, resolved.Path);
        Assert.Null(resolved.Refusal);
    }

    [Fact]
    public async Task An_unknown_name_resolves_to_nothing_and_the_description_lists_the_known_names()
    {
        using var root = new TempDir();
        TestGit.Repo(root.Path);
        var known = RepositoryNames.List([root.Path]);

        var resolved = await RepositoryNames.ResolveAsync("someone/elsewhere", known, CancellationToken.None);

        Assert.Null(resolved.Path);
        Assert.Null(resolved.Refusal);
        Assert.Equal("repo", RepositoryNames.Describe(known));
    }

    [Fact]
    public void Two_checkouts_with_one_folder_name_resolve_only_by_forge_name()
    {
        KnownRepository[] known = [new("app", "/a/app", "one/app"), new("app", "/b/app", null)];

        Assert.Null(RepositoryNames.Resolve("app", known));
        Assert.Equal("/a/app", RepositoryNames.Resolve("one/app", known));
        Assert.Null(RepositoryNames.Resolve(".", known));
    }

    [Fact]
    public void An_owner_name_does_not_resolve_to_a_folder_of_that_name_mapped_to_another_owner()
    {
        KnownRepository[] known = [new("react", "/a/react", "facebook/react")];

        Assert.Null(RepositoryNames.Resolve("someone/react", known));
        Assert.Equal("/a/react", RepositoryNames.Resolve("facebook/react", known));
        Assert.Equal("/a/react", RepositoryNames.Resolve("react", known));
    }

    [Fact]
    public async Task An_owner_name_does_not_resolve_to_a_folder_whose_origin_is_another_repository()
    {
        using var root = new TempDir();
        var repo = TestGit.Repo(root.Path);
        TestGit.SetOrigin(repo, "https://github.com/acme/repo.git");

        var resolved = await RepositoryNames.ResolveAsync("someone/repo", RepositoryNames.List([root.Path]), CancellationToken.None);

        Assert.Null(resolved.Path);
        Assert.Contains("whose origin is acme/repo", resolved.Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_owner_name_resolves_to_a_folder_whose_origin_is_that_repository()
    {
        using var root = new TempDir();
        var repo = TestGit.Repo(root.Path);
        TestGit.SetOrigin(repo, "https://github.com/acme/repo.git");

        var resolved = await RepositoryNames.ResolveAsync("Acme/repo", RepositoryNames.List([root.Path]), CancellationToken.None);

        Assert.Equal(repo.Path, resolved.Path);
        Assert.Null(resolved.Refusal);
    }

    [Fact]
    public async Task Managed_clones_are_known_by_owner_and_name()
    {
        using var root = new TempDir();
        var clonesRoot = Path.Combine(root.Path, "repos");
        Directory.CreateDirectory(Path.Combine(clonesRoot, "acme"));
        TestGit.Repo(Path.Combine(clonesRoot, "acme"));

        var known = Assert.Single(RepositoryNames.List([clonesRoot], clonesRoot));

        Assert.Equal("acme/repo", known.Forge);
        Assert.Equal(known.Path, (await RepositoryNames.ResolveAsync("https://github.com/acme/repo", [known], CancellationToken.None)).Path);
    }

    [Fact]
    public async Task Heads_carry_the_commit_each_checkout_has_checked_out()
    {
        using var root = new TempDir();
        var repo = TestGit.Repo(root.Path);

        var head = Assert.Single(await RepositoryNames.HeadsAsync(RepositoryNames.List([root.Path]), CancellationToken.None));

        Assert.Equal(repo.Commit, head.Commit);
        Assert.Equal("repo", head.Name);
    }
}
