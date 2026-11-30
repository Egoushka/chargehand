using System.Text.Json;
using System.Text.Json.Serialization;

namespace Chargehand.Automation;

public enum BoardPhase { Running, Done }

/// <summary>A task intake started for a board item, from the claim to the post that says how the batch ended. <see cref="Started"/> is null while the item is claimed and its batch is not yet started.</summary>
public sealed record BoardTask(string Item, string Title, string? BatchRunId, string TaskId, string Repository, DateTimeOffset? Started, BoardPhase Phase = BoardPhase.Running);

/// <summary>What board intake remembers between polls and across a restart (ADR 0102), in one JSON file written whole through a temporary file. <see cref="Handled"/> holds every item acted on as
/// <c>&lt;item id&gt;@&lt;updated at&gt;</c> and only grows: the owner putting an item back in the inbox changes its update time, so it is a new trigger.</summary>
public sealed class BoardState
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    private readonly string? _path;

    public BoardState()
    {
    }

    private BoardState(string path) => _path = path;

    public HashSet<string> Handled { get; init; } = [];

    /// <summary>Items skipped for a reason, by key, so each is written to the log once.</summary>
    public HashSet<string> Skipped { get; init; } = [];

    public List<BoardTask> Tasks { get; init; } = [];

    /// <summary>Triggers whose batch began to start, by key, with the time: saved before the start, so after a crash the run log tells whether the batch exists (<see cref="TriggeredStart"/>).</summary>
    public Dictionary<string, DateTimeOffset> Starting { get; init; } = [];

    /// <summary>When board batches started, for the hourly brake; entries older than a day are dropped when the state is saved.</summary>
    public List<DateTimeOffset> Starts { get; init; } = [];

    public static BoardState Load(string path)
    {
        if (!File.Exists(path))
            return new BoardState(path);
        var state = JsonSerializer.Deserialize<BoardState>(File.ReadAllText(path), Json) ?? throw new InvalidDataException($"{path}: empty intake state");
        return new BoardState(path) { Handled = state.Handled ?? [], Skipped = state.Skipped ?? [], Tasks = state.Tasks ?? [], Starting = state.Starting ?? [], Starts = state.Starts ?? [] };
    }

    public void Replace(BoardTask old, BoardTask updated) => Tasks[Tasks.IndexOf(old)] = updated;

    public void Save(DateTimeOffset now)
    {
        Starts.RemoveAll(s => s <= now - TimeSpan.FromDays(1));
        if (_path is null)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var temp = $"{_path}.tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, _path, overwrite: true);
    }
}
