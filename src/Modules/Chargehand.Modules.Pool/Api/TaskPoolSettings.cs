namespace Chargehand.Modules.Pool.Api;

/// <summary>The profile's <c>http.pool</c> (ADR 0099): the task pool's ceiling, its decisions valve and its file.</summary>
/// <param name="WorkerTokens">The tokens one worker may use before it hands its scope to a successor.</param>
/// <param name="MaxOpenDecisions">Open decisions waiting on the owner at or below which the governor may start a worker.</param>
/// <param name="Database">The SQLite file; null: <c>pool.db</c> beside the run log.</param>
/// <param name="MaxBatchBytes">The UTF-8 bytes of titles and bodies one claim may take; the rest stays queued for the next claim. A single larger item is still claimed alone.</param>
/// <param name="MaxQueued">The queued items the pool holds at most; <c>enqueue</c> refuses with <c>full</c> beyond it, so a runaway producer cannot fill the disk.</param>
/// <param name="Board">Turns on the board producer (A7): planned wheelhouse board items of a <c>runner = "chargehand"</c> kind become pool items. Null: the producer is not there.</param>
/// <param name="CacheReadUsdPerMillionTokens">The live provider's cache-read price (ADR 0099 addendum, 2026-12-09): with <see cref="CacheWriteUsdPerMillionTokens"/>, prices whether a
/// worker keeps its scope's next item or hands it to a fresh successor. Null (the default): the batch-continuation check is off and only <see cref="WorkerTokens"/> bounds a worker.</param>
/// <param name="CacheWriteUsdPerMillionTokens">The live provider's cache-write price; null with the same effect as a null <see cref="CacheReadUsdPerMillionTokens"/>.</param>
/// <param name="EconomicsSamples">Recent workers or items the median of each term (ADR 0099 addendum) reads at most; a starting value.</param>
public sealed record TaskPoolSettings(long WorkerTokens = 150_000, int MaxOpenDecisions = 5, string? Database = null, long MaxBatchBytes = 64 * 1024, int MaxQueued = 1000,
    BoardProducerSettings? Board = null, decimal? CacheReadUsdPerMillionTokens = null, decimal? CacheWriteUsdPerMillionTokens = null, int EconomicsSamples = 20)
{
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (WorkerTokens <= 0)
            problems.Add("worker_tokens must be a positive number of tokens");
        if (MaxOpenDecisions < 0)
            problems.Add("max_open_decisions must be zero or more");
        if (Database is { } db && string.IsNullOrWhiteSpace(db))
            problems.Add("database must name a file or be left out");
        if (MaxBatchBytes <= 0)
            problems.Add("max_batch_bytes must be a positive number of bytes");
        if (MaxQueued <= 0)
            problems.Add("max_queued must be a positive number of items");
        if (CacheReadUsdPerMillionTokens is <= 0)
            problems.Add("cache_read_usd_per_million_tokens must be a positive price or left out");
        if (CacheWriteUsdPerMillionTokens is <= 0)
            problems.Add("cache_write_usd_per_million_tokens must be a positive price or left out");
        if (EconomicsSamples <= 0)
            problems.Add("economics_samples must be a positive number of workers or items");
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
