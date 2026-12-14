using Chargehand.Automation;
using Chargehand.Modules.Intake.Api;

namespace Chargehand.Tests;

/// <summary>A board that holds items in memory and records what intake writes.</summary>
internal sealed class FakeBoard : IBoardHost
{
    public List<BoardItem> Items { get; } = [];

    public List<string> Claims { get; } = [];

    public List<(string Item, string Text)> Posts { get; } = [];

    public List<string> Reviews { get; } = [];

    public bool ClaimConflict { get; set; }

    public Task<IReadOnlyList<BoardItem>> ListAsync(string state, CancellationToken ct) => Task.FromResult<IReadOnlyList<BoardItem>>([.. Items.Where(i => i.State == state)]);

    public Task<BoardItem> ShowAsync(string id, CancellationToken ct) => Task.FromResult(Items.Single(i => i.Id == id));

    public Task ClaimAsync(string id, CancellationToken ct)
    {
        if (ClaimConflict)
            throw new IntakeException("the board answered 409 to board_claim: lane overlap", 409);
        Claims.Add(id);
        var at = Items.FindIndex(i => i.Id == id);
        Items[at] = Items[at] with { State = "active", Owner = "intake" };
        return Task.CompletedTask;
    }

    public Task PostAsync(string id, string text, CancellationToken ct)
    {
        Posts.Add((id, text));
        return Task.CompletedTask;
    }

    public Task ReviewAsync(string id, CancellationToken ct)
    {
        Reviews.Add(id);
        var at = Items.FindIndex(i => i.Id == id);
        Items[at] = Items[at] with { State = "review" };
        return Task.CompletedTask;
    }
}

/// <summary>Board intake wired to fakes, with its state in a file so a restart can be tried.</summary>
internal sealed class BoardRig : IDisposable
{
    private readonly TempDir _dir = new();

    public BoardRig(AutomationBoard? settings = null)
    {
        Settings = settings ?? Defaults();
        Starter = new FakeStarter(Log);
        Intake = Build();
    }

    public static AutomationBoard Defaults(int concurrent = 2, int perHour = 30) => new("https://board.example.test", "/keys/intake", "/srv/ws", MaxConcurrent: concurrent, MaxStartsPerHour: perHour);

    public AutomationBoard Settings { get; }

    public FakeBoard Board { get; } = new();

    public FakeRunLog Log { get; } = new();

    public FakeStarter Starter { get; }

    public FakeHeads Heads { get; } = new();

    public ManualTimeProvider Time { get; } = new();

    public List<string> Warnings { get; } = [];

    public double? Load { get; set; } = 0;

    public HashSet<string> Present { get; } = ["/srv/ws/personal/repo"];

    private bool Exists(string path) => Present.Contains(path);

    public BoardIntake Intake { get; private set; }

    private string StatePath => Path.Combine(_dir.Path, "intake", "board.json");

    public BoardState State => BoardState.Load(StatePath);

    private BoardIntake Build() => new(Settings, Board, Log, Heads, BoardState.Load(StatePath), () => Load, Time, Warnings.Add, exists: Exists);

    /// <summary>A new process on the same state file.</summary>
    public void Restart() => Intake = Build();

    public Task Poll() => Intake.PollAsync(Starter, default);

    public BoardItem Item(string id, string state = "inbox", string? work = "build", string[]? paths = null, bool checks = true, long updated = 1000) =>
        Add(new BoardItem(id, "task", "Add a retry", work, state, null, "The client gives up on the first error.", paths ?? ["personal/repo/**"],
            checks ? [new BoardCheck("tests", "dotnet test")] : [], updated));

    private BoardItem Add(BoardItem item)
    {
        Board.Items.RemoveAll(i => i.Id == item.Id);
        Board.Items.Add(item);
        return item;
    }

    public static Chargehand.Modules.Tasks.Api.TaskOutcome Pr(string id, string url = "https://github.example.test/octo/repo/pull/9") => IntakeRig.Pr(BoardGoal.TaskId(id), url);

    public void Dispose() => _dir.Dispose();
}
