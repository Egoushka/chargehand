using System.Text.Json;
using System.Text.Json.Nodes;
using Chargehand.Kernel;

namespace Chargehand.Modules.Oversight.Api;

/// <summary>What <see cref="JsonlLearningStore"/> knows of its file without reading it again: the file is append-only, so each read decodes only the lines added since the last one and keeps the latest record of each
/// attempt. Before this, every read (each console batch view, the learn report, the budget, the integrator's polls) read and decoded the whole file, which was most of the server's allocation. A file that shrank is
/// read again from the start. The entries handed out are built once per change to the file.</summary>
internal sealed class LearningIndex(string path)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private long _offset;
    private long _scannedTo;
    private IReadOnlyList<LearningEntry>? _all, _withoutBench;

    public Dictionary<(string, string, string), LearningRecord> Tasks { get; private set; } = [];

    private Dictionary<string, PrOutcomeRecord> Outcomes { get; set; } = [];

    private Dictionary<string, AutopsyRecord> Autopsies { get; set; } = [];

    /// <summary>One entry per task attempt, oldest first; the same list until the file gains a line.</summary>
    public IReadOnlyList<LearningEntry> Entries(bool includeBench) => includeBench
        ? _all ??= Build(includeBench: true)
        : _withoutBench ??= Build(includeBench: false);

    /// <summary>Brings the index up to the end of the file, then runs <paramref name="read"/> over it; the index is not shared while it runs.</summary>
    public async Task<T> ReadAsync<T>(Func<LearningIndex, T> read, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            await RefreshAsync(ct);
            return read(this);
        }
        finally
        {
            Gate.Release();
        }
    }

    private IReadOnlyList<LearningEntry> Build(bool includeBench) =>
        [.. Tasks.Values.Where(t => includeBench || !t.Bench).OrderBy(t => t.At).Select(t => new LearningEntry(t, Outcomes.GetValueOrDefault(t.RunId), Autopsies.GetValueOrDefault(t.RunId)))];

    private async Task RefreshAsync(CancellationToken ct)
    {
        var info = new FileInfo(path);
        var length = info.Exists ? info.Length : 0;
        if (length < _offset)
            Reset();
        // Nothing new: the file ends where the last scan ended, which is past _offset when the last line has no newline yet (it is read again only when the file grows).
        if (length == _offset || length == _scannedTo)
            return;
        WorkCounters.Add("learning scan");
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        file.Seek(_offset, SeekOrigin.Begin);
        var buffer = new byte[64 * 1024];
        var filled = 0;
        while (true)
        {
            if (filled == buffer.Length)
                Array.Resize(ref buffer, buffer.Length * 2);
            var read = await file.ReadAsync(buffer.AsMemory(filled), ct);
            if (read == 0)
            {
                _scannedTo = _offset + filled;
                return;
            }
            filled += read;
            var from = 0;
            int end;
            // Only newline-terminated lines are complete: what follows the last newline is a writer mid-append, and is read again next time.
            while ((end = Array.IndexOf(buffer, (byte)'\n', from, filled - from)) >= 0)
            {
                if (end > from)
                    Add(buffer.AsSpan(from, end - from));
                from = end + 1;
            }
            Buffer.BlockCopy(buffer, from, buffer, 0, filled - from);
            filled -= from;
            _offset += from;
        }
    }

    private void Reset()
    {
        _offset = 0;
        _scannedTo = 0;
        Tasks = [];
        Outcomes = [];
        Autopsies = [];
        (_all, _withoutBench) = (null, null);
    }

    /// <summary>A line that is not a record, or not JSON, is skipped; the rest of the file still reads.</summary>
    private void Add(ReadOnlySpan<byte> line)
    {
        try
        {
            WorkCounters.Add("learning decode");
            if (JsonNode.Parse(line) is not JsonObject node)
                return;
            switch (node["type"]?.GetValue<string>())
            {
                case "task" when node.Deserialize(LearningJsonContext.Default.LearningRecord) is { } task:
                    Tasks[(task.BatchId, task.TaskId, task.RunId)] = task;
                    break;
                case "pr_outcome" when node.Deserialize(LearningJsonContext.Default.PrOutcomeRecord) is { } outcome:
                    Outcomes[outcome.RunId] = outcome;
                    break;
                case "autopsy" when node.Deserialize(LearningJsonContext.Default.AutopsyRecord) is { } autopsy:
                    Autopsies[autopsy.RunId] = autopsy;
                    break;
                default:
                    return;
            }
            (_all, _withoutBench) = (null, null);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
        }
    }
}
