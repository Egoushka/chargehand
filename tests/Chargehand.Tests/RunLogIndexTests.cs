using System.Text;
using Chargehand.Contracts;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Tests;

/// <summary>The server reads the run log on every poll and console request (admission, the account standing, the home and wheelhouse polls). A read that finds nothing new must not parse the file again: before the
/// index, each one parsed all of it, about a core of steady CPU on the server.</summary>
public class RunLogIndexTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly string _dir = Directory.CreateTempSubdirectory("run-log-index").FullName;

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Reads_that_find_nothing_new_do_not_scan_the_file_again()
    {
        var (log, _) = await Seeded();
        var ct = CancellationToken.None;

        for (var poll = 0; poll < 50; poll++)
        {
            await log.SpendAsync("alice", Now.AddDays(-1), ct);
            await log.SubscriptionReadingsAsync("alice", Now.AddDays(-1), ct);
            await log.SubscriptionUsageAsync(Now.AddDays(-1), ct);
            await log.ListAsync(new RunListQuery(), ct);
            await log.ReadAsync("r1", ct);
            await log.ReadRunsAsync(ct);
        }

        Assert.Equal(1, log.Scans);
    }

    [Fact]
    public async Task Run_index_reads_that_find_nothing_new_decode_no_record_again()
    {
        var (log, path) = await Seeded();
        var ct = CancellationToken.None;
        var first = await log.ReadRunsAsync(ct);
        var decoded = log.Loads;
        Assert.Equal(2, decoded);

        for (var poll = 0; poll < 50; poll++)
        {
            Assert.Same(first, await log.ReadRunsAsync(ct));
            await log.ListAsync(new RunListQuery(), ct);
        }

        Assert.Equal(decoded, log.Loads);

        // A new start line is new input: the new record is decoded, the records already held are not, and then nothing again.
        await log.AppendAsync(new StartRecord("r3", Now.AddMinutes(2), new string('0', 32), Runs.DraftRequest(), 1, null, "boot", "alice"), ct);
        var second = await log.ReadRunsAsync(ct);
        Assert.Equal(3, second.Starts.Count);
        Assert.Equal(decoded + 1, log.Loads);
        Assert.Same(second, await log.ReadRunsAsync(ct));
        Assert.Equal(decoded + 1, log.Loads);

        // A call line changes neither the starts nor the runs, so the console's run index stays as it was.
        await File.AppendAllTextAsync(path, "{\"type\":\"call\",\"run_id\":\"r3\"}\n");
        Assert.Same(second, await log.ReadRunsAsync(ct));
        GC.KeepAlive(first);
    }

    [Fact]
    public async Task A_partial_last_line_is_not_scanned_again_until_the_file_grows()
    {
        var (log, path) = await Seeded();
        var ct = CancellationToken.None;
        await File.AppendAllTextAsync(path, "{\"type\":\"start\",\"run_");

        for (var poll = 0; poll < 50; poll++)
            await log.ListAsync(new RunListQuery(), ct);

        Assert.Equal(1, log.Scans);
        await File.AppendAllTextAsync(path, "id\":\"r9\"");
        await log.ListAsync(new RunListQuery(), ct);
        Assert.Equal(2, log.Scans);
    }

    [Fact]
    public async Task A_read_after_an_append_scans_only_what_was_added()
    {
        var (log, path) = await Seeded();
        var ct = CancellationToken.None;
        await log.SpendAsync("alice", Now.AddDays(-1), ct);
        var before = new FileInfo(path).Length;

        await log.AppendAsync(new StartRecord("r3", Now, new string('0', 32), Runs.DraftRequest(), 1, null, "boot", "alice"), ct);
        await File.AppendAllTextAsync(path, "{\"type\":\"start\",\"run_");

        Assert.Equal(["r3", "r2", "r1"], (await log.ListAsync(new RunListQuery(), ct)).Select(r => r.RunId).OrderDescending());
        Assert.Equal(2, log.Scans);
        Assert.True(before < new FileInfo(path).Length);
        Assert.Equal("r3", (await log.ReadAsync("r3", ct)).Start?.RunId);
    }

    [Fact]
    public async Task A_log_that_shrank_is_read_again_from_the_start()
    {
        var (log, path) = await Seeded();
        var ct = CancellationToken.None;
        Assert.Equal(2, (await log.ReadRunsAsync(ct)).Starts.Count);

        await File.WriteAllTextAsync(path, (await File.ReadAllLinesAsync(path)).First() + "\n", new UTF8Encoding(false));

        Assert.Single((await log.ReadRunsAsync(ct)).Starts);
        Assert.Null((await log.ReadAsync("r2", ct)).Start);
    }

    private async Task<(JsonlRunLog Log, string Path)> Seeded()
    {
        var path = Path.Combine(_dir, "runs.jsonl");
        var log = new JsonlRunLog(path);
        var request = Runs.DraftRequest();
        await log.AppendAsync(new StartRecord("r1", Now, new string('0', 32), request, 1, null, "boot", "alice"), CancellationToken.None);
        await log.AppendAsync(new StartRecord("r2", Now.AddMinutes(1), new string('0', 32), request, 1, null, "boot", "bob"), CancellationToken.None);
        return (log, path);
    }
}
