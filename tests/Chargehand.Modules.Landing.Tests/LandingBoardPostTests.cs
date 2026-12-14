using System.Globalization;
using System.Text;
using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;
using Chargehand.Tests;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>Tests that a finished landing posts its status to the board item (guard a of the 48h review).</summary>
public sealed class LandingBoardPostTests : IDisposable
{
    private const string Repo = "owner/app";
    private const string BoardItemId = "b-db642dd5";
    private static readonly LandingCheck Unit = new("unit", "run-tests");
    private readonly TempDir _dir = new();
    private readonly string _remote;
    private readonly PassingRunner _runner = new();
    private readonly RecordingBoardPoster _board = new();
    private LandingService _svc;
    private int _agents;

    public LandingBoardPostTests()
    {
        _remote = Path.Combine(_dir.Path, "remote.git");
        Git(_dir.Path, "init", "-q", "--bare", "-b", "main", _remote);
        var seed = Clone();
        File.WriteAllText(Path.Combine(seed, "a.txt"), "one\ntwo\nthree\n");
        File.WriteAllText(Path.Combine(seed, "b.txt"), "alpha\nbeta\ngamma\n");
        Git(seed, "add", "-A");
        Git(seed, "commit", "-q", "-m", "base");
        Git(seed, "push", "-q", "origin", "HEAD:refs/heads/main");
        _svc = NewService(new GitMirror(), _board);
        _svc.InitRepoAsync(Repo, _remote).GetAwaiter().GetResult();
    }

    public void Dispose() => _dir.Dispose();

    private LandingService NewService(ILandingMirror? mirror, RecordingBoardPoster board, IReadOnlyList<string>? terms = null) =>
        new(new LandingOptions(Path.Combine(_dir.Path, "svc"), Terms: terms), mirror, _runner, boardPoster: board);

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
        if (r.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)}: {r.Stderr}");
        return r.Stdout.Trim();
    }

    private string Clone()
    {
        var path = Path.Combine(_dir.Path, "agent-" + _agents++);
        Git(_dir.Path, "clone", "-q", _remote, path);
        return path;
    }

    private LandSubmission Change(string id, string? boardItemId, params (string File, string Content)[] files)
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
        return new LandSubmission(Repo, id, Git(wt, "rev-parse", "HEAD"), [Unit], BoardItemId: boardItemId);
    }

    [Fact]
    public async Task A_landing_with_board_item_id_posts_landed_status_to_the_board()
    {
        var sub = Change("test-landed", BoardItemId, ("a.txt", "one\ntwo\nthree\nfour\n"));
        var result = await _svc.SubmitAsync(sub);
        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Single(_board.Posts);
        Assert.Equal(BoardItemId, _board.Posts[0].ItemId);
        Assert.Contains("Landing test-landed landed", _board.Posts[0].Text);
        Assert.Contains("commit", _board.Posts[0].Text);
    }

    [Fact]
    public async Task A_landing_with_board_item_id_posts_failed_status_to_the_board_on_rejection()
    {
        var sub = Change("test-failed", BoardItemId, ("conf.txt", "token = ghp_" + new string('A', 40) + "\n"));
        var result = await _svc.SubmitAsync(sub);
        Assert.Equal(LandOutcome.Rejected, result.Outcome);
        Assert.Single(_board.Posts);
        Assert.Equal(BoardItemId, _board.Posts[0].ItemId);
        Assert.Contains("Landing test-failed failed", _board.Posts[0].Text);
        Assert.Contains("scan", _board.Posts[0].Text);
    }

    [Fact]
    public async Task A_landing_without_board_item_id_does_not_post_to_the_board()
    {
        var sub = Change("test-no-board", null, ("a.txt", "one\ntwo\nthree\nfour\n"));
        var result = await _svc.SubmitAsync(sub);
        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Empty(_board.Posts);
    }

    [Fact]
    public void The_board_item_id_survives_the_wire()
    {
        var sub = new LandSubmission(Repo, "wire", "abc", [Unit], BoardItemId: BoardItemId);
        using var doc = System.Text.Json.JsonDocument.Parse(LandingWire.Submit(sub));
        Assert.Equal(BoardItemId, LandingWire.ParseSubmit(doc.RootElement, out _)!.BoardItemId);
        using var bare = System.Text.Json.JsonDocument.Parse(LandingWire.Submit(sub with { BoardItemId = null }));
        Assert.Null(LandingWire.ParseSubmit(bare.RootElement, out _)!.BoardItemId);
    }

    private sealed class PassingRunner : ICheckRunner
    {
        public Task<CheckRun> RunAsync(string dir, LandingCheck check, IReadOnlyDictionary<string, string> env, CancellationToken ct) =>
            Task.FromResult(new CheckRun(true, [], "ok", null, TimeSpan.Zero));
    }

    /// <summary>Records the posts a landing makes.</summary>
    private sealed class RecordingBoardPoster : ILandingBoardPoster
    {
        public readonly List<(string ItemId, string Text)> Posts = [];

        public Task PostAsync(string itemId, string text, CancellationToken ct)
        {
            Posts.Add((itemId, text));
            return Task.CompletedTask;
        }
    }
}
