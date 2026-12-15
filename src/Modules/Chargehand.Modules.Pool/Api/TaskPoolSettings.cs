namespace Chargehand.Modules.Pool.Api;

/// <summary>The profile's <c>http.pool</c> (ADR 0099): the task pool's ceiling, its decisions valve and its file.</summary>
/// <param name="WorkerTokens">The tokens one worker may use before it hands its scope to a successor.</param>
/// <param name="MaxOpenDecisions">Opt-in valve: when set, no worker starts while more decisions than this wait on the owner. Null (the default): the owner's attention never stops work, because a held pool idles while the owner sleeps.</param>
/// <param name="Database">The SQLite file; null: <c>pool.db</c> beside the run log.</param>
/// <param name="MaxBatchBytes">The UTF-8 bytes of titles and bodies one claim may take; the rest stays queued for the next claim. A single larger item is still claimed alone.</param>
/// <param name="MaxQueued">The queued items the pool holds at most; <c>enqueue</c> refuses with <c>full</c> beyond it, so a runaway producer cannot fill the disk.</param>
/// <param name="Board">Turns on the board producer (A7): planned wheelhouse board items of a <c>runner = "chargehand"</c> kind become pool items. Null: the producer is not there.</param>
public sealed record TaskPoolSettings(long WorkerTokens = 150_000, int? MaxOpenDecisions = null, string? Database = null, long MaxBatchBytes = 64 * 1024, int MaxQueued = 1000, BoardProducerSettings? Board = null)
{
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (WorkerTokens <= 0)
            problems.Add("worker_tokens must be a positive number of tokens");
        if (MaxOpenDecisions is < 0)
            problems.Add("max_open_decisions must be zero or more");
        if (Database is { } db && string.IsNullOrWhiteSpace(db))
            problems.Add("database must name a file or be left out");
        if (MaxBatchBytes <= 0)
            problems.Add("max_batch_bytes must be a positive number of bytes");
        if (MaxQueued <= 0)
            problems.Add("max_queued must be a positive number of items");
        if (Board?.Problems() is { Count: > 0 } board)
            problems.AddRange(board);
        return problems;
    }
}

/// <summary>The pool's <c>board</c> block: where the producer reads the board and when it looks.</summary>
/// <param name="Wh">The wheelhouse <c>bin/wh</c> script the producer runs with <c>node</c>.</param>
/// <param name="KindsFile">The workspace <c>work-kinds.toml</c>.</param>
/// <param name="EverySeconds">Seconds between two reads of the board.</param>
/// <param name="NightStartHourUtc">The UTC hour the night window opens (a starting value, 22:00 in Kyiv winter).</param>
/// <param name="NightEndHourUtc">The UTC hour it closes (Yehor's wake time, a starting value).</param>
public sealed record BoardProducerSettings(string? Wh = null, string? KindsFile = null, int EverySeconds = 300, int NightStartHourUtc = 20, int NightEndHourUtc = 5)
{
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(Wh))
            problems.Add("board.wh must name the wheelhouse bin/wh script");
        if (string.IsNullOrWhiteSpace(KindsFile))
            problems.Add("board.kinds_file must name the work-kinds.toml file");
        if (EverySeconds <= 0)
            problems.Add("board.every_seconds must be a positive number of seconds");
        if (NightStartHourUtc is < 0 or > 23 || NightEndHourUtc is < 0 or > 23)
            problems.Add("board.night_start_hour_utc and board.night_end_hour_utc must be hours 0 to 23");
        return problems;
    }
}
