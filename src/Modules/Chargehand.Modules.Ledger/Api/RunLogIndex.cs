using System.Text.Json;
using Chargehand.Contracts;
using Chargehand.Kernel;

namespace Chargehand.Modules.Ledger.Api;

internal readonly record struct LineRef(long Offset, int Length);

internal readonly record struct SpendStart(string? Actor, string? ParentRunId, bool Driven, string? BootId, int Pid);

internal readonly record struct SpendRun(DateTimeOffset Finished, decimal? Usd, string? Credential, long Tokens);

internal readonly record struct SpendCall(string RunId, DateTimeOffset Started, decimal? Usd, string? Credential, long Tokens);

internal readonly record struct UsageCall(string RunId, DateTimeOffset Started, SubscriptionUsage Usage);

/// <summary>What the readers of <see cref="JsonlRunLog"/> need from the log without reading it again: the file is append-only, so each query parses only the lines added since the last one and keeps a compact
/// row per line, not the line. Before this, every read (the console, the account standing, the intake's admission, the home and wheelhouse polls) parsed the whole file, which at tens of megabytes was
/// about a core of steady CPU on the server. A file that shrank is read again from the start.</summary>
internal sealed class RunLogIndex(string path, Func<ReadOnlyMemory<byte>, long, JsonDocument?> parse)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private long _offset;
    private long _lines;
    private long _scannedTo;

    /// <summary>How many times the log's bytes were read, in whole or in part, since this index began: a read that finds nothing new costs none.</summary>
    public long Scans { get; private set; }

    /// <summary>How many records were decoded from the file by <see cref="LoadAsync{T}"/>: a read that finds nothing new and wants records already decoded costs none.</summary>
    public long Loads { get; private set; }

    /// <summary>Changes whenever a start or run line is added or the index is read again from the start: what the console's run index (starts and runs) was decoded from.</summary>
    public long RunsVersion { get; private set; }

    /// <summary>The starts and runs last decoded, held for as long as the log is: a weak hold lost them at every full collection, and on a polled server each decode of the whole log then caused the next one.</summary>
    public RunLogData? RunsDecoded { get; set; }

    /// <summary>Where the starts of <see cref="RunsDecoded"/> are in the file, in its order.</summary>
    public LineRef[] DecodedStarts { get; set; } = [];

    /// <summary>Where the runs of <see cref="RunsDecoded"/> are in the file, in its order.</summary>
    public LineRef[] DecodedRuns { get; set; } = [];

    /// <summary>The run list's part of each start line, in the order the runs first appear.</summary>
    public Dictionary<string, RunStart> StartRows { get; private set; } = [];

    /// <summary>The run list's part of each run line.</summary>
    public Dictionary<string, RunEnd> EndRows { get; private set; } = [];

    public Dictionary<string, LineRef> Starts { get; private set; } = [];

    public Dictionary<string, LineRef> Runs { get; private set; } = [];

    public Dictionary<string, List<LineRef>> CallLines { get; private set; } = [];

    public Dictionary<string, SpendStart> SpendStarts { get; private set; } = [];

    public Dictionary<string, SpendRun> SpendRuns { get; private set; } = [];

    public List<SpendCall> SpendCalls { get; private set; } = [];

    /// <summary>Every actor a start line of the run named, for a log in which a run was started more than once.</summary>
    public Dictionary<string, HashSet<string>> ActorsOf { get; private set; } = [];

    public List<UsageCall> Usage { get; private set; } = [];

    /// <summary>Brings the index up to the end of the file, then runs <paramref name="read"/> over it; the index is not shared while it runs.</summary>
    public async Task<T> ReadAsync<T>(Func<RunLogIndex, T> read, CancellationToken ct)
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

    private async Task RefreshAsync(CancellationToken ct)
    {
        var info = new FileInfo(path);
        var length = info.Exists ? info.Length : 0;
        if (length < _offset)
            Reset();
        // Nothing new: the file ends where the last scan ended, which is past _offset when another process was mid-append (the tail is read again only when it grows).
        if (length == _offset || length == _scannedTo)
            return;
        Scans++;
        WorkCounters.Add("runlog scan");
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
            // Only newline-terminated lines are complete: what follows the last newline is another process mid-append, and is read again next time.
            while ((end = Array.IndexOf(buffer, (byte)'\n', from, filled - from)) >= 0)
            {
                _lines++;
                if (end > from && parse(buffer.AsMemory(from, end - from), _lines) is { } document)
                {
                    using (document)
                        Add(document.RootElement, new LineRef(_offset + from, end - from));
                }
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
        _lines = 0;
        _scannedTo = 0;
        RunsVersion++;
        RunsDecoded = null;
        DecodedStarts = [];
        DecodedRuns = [];
        StartRows = [];
        EndRows = [];
        Starts = [];
        Runs = [];
        CallLines = [];
        SpendStarts = [];
        SpendRuns = [];
        SpendCalls = [];
        ActorsOf = [];
        Usage = [];
    }

    private void Add(JsonElement root, LineRef at)
    {
        switch (StringOf(root, "type"))
        {
            case "start":
                var start = root.Deserialize(LedgerJsonContext.Default.StartRecord)!;
                RunsVersion++;
                Starts[start.RunId] = at;
                StartRows[start.RunId] = RunStart.Of(start);
                SpendStarts[start.RunId] = new(start.Actor, start.ParentRunId, start.Request.Driven is not null, start.BootId, start.Pid);
                if (start.Actor is { } actor)
                {
                    if (!ActorsOf.TryGetValue(start.RunId, out var actors))
                        ActorsOf[start.RunId] = actors = [];
                    actors.Add(actor);
                }
                break;
            case "run":
                var run = root.Deserialize(LedgerJsonContext.Default.RunRecord)!;
                RunsVersion++;
                Runs[run.RunId] = at;
                EndRows[run.RunId] = RunEnd.Of(run);
                SpendRuns[run.RunId] = new(run.Finished, run.Result.Usage.Usd, run.Credential, run.Result.Usage.Input + run.Result.Usage.Output);
                break;
            case "call":
                var call = root.Deserialize(LedgerJsonContext.Default.CallRecord)!;
                if (!CallLines.TryGetValue(call.RunId, out var lines))
                    CallLines[call.RunId] = lines = [];
                lines.Add(at);
                SpendCalls.Add(new(call.RunId, call.Started, call.Usd, call.Credential, call.Tokens is { } t ? t.Input + t.Output : 0));
                if (call.SubscriptionUsage is { } usage)
                    Usage.Add(new(call.RunId, call.Started, usage));
                break;
        }
    }

    private static string? StringOf(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>The records at <paramref name="lines"/>, read from the file one seek each.</summary>
    public async Task<List<T>> LoadAsync<T>(IReadOnlyList<LineRef> lines, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken ct)
    {
        List<T> records = new(lines.Count);
        if (lines.Count == 0)
            return records;
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.RandomAccess);
        var buffer = new byte[4096];
        foreach (var line in lines)
        {
            if (buffer.Length < line.Length)
                buffer = new byte[line.Length];
            file.Seek(line.Offset, SeekOrigin.Begin);
            await file.ReadExactlyAsync(buffer.AsMemory(0, line.Length), ct);
            records.Add(JsonSerializer.Deserialize(buffer.AsSpan(0, line.Length), type)!);
            Loads++;
            WorkCounters.Add("runlog load");
            WorkCounters.Add("runlog load bytes", line.Length);
        }
        return records;
    }
}
