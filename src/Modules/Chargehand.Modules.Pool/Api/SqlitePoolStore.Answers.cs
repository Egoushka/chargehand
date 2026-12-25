using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Chargehand.Modules.Pool.Api;

/// <summary>Who wants to hear how a job ended, and what it ended with (ADR 0114). A row stays unanswered until its delivery is acknowledged, so a delivery lost on the way is offered again.</summary>
public sealed partial class SqlitePoolStore
{
    // Like JobsSchema: made on every open, no version of their own, ignored by an older build.
    private const string AnswersSchema = """
        CREATE TABLE IF NOT EXISTS job_replies (
            job TEXT NOT NULL,
            reply_to TEXT NOT NULL,
            asked_at TEXT NOT NULL,
            delivered_at TEXT NULL,
            delivered_via TEXT NULL,
            PRIMARY KEY (job, reply_to));
        CREATE INDEX IF NOT EXISTS job_replies_open ON job_replies (job) WHERE delivered_at IS NULL;
        CREATE TABLE IF NOT EXISTS job_results (
            job TEXT PRIMARY KEY,
            summary TEXT NULL,
            tokens INTEGER NULL,
            items INTEGER NOT NULL,
            at TEXT NOT NULL);
        """;

    // derive: a short result, a few paragraphs at most; the branch and pull request hold the work itself.
    private const int MaxSummary = 2000;

    private const string AnswerColumns = "j.id, r.reply_to, j.item_key, j.state, j.repository, j.goal, j.ask, i.reason, o.summary, o.tokens, o.items, j.updated_at, j.created_at, i.priority, i.area";

    private const string AnswerFrom = " FROM jobs j LEFT JOIN items i ON i.key = j.item_key LEFT JOIN job_results o ON o.job = j.id ";

    private static void AddReply(SqliteConnection db, SqliteTransaction tx, string job, string replyTo, DateTimeOffset now) =>
        Command(db, tx, "INSERT OR IGNORE INTO job_replies (job, reply_to, asked_at) VALUES ($job, $to, $at);",
            ("$job", job), ("$to", replyTo), ("$at", Stamp(now))).ExecuteNonQuery();

    /// <summary>Keeps what a worker ended with on the job of each item it held. Written before the items end, so no answer leaves without it.</summary>
    public Task RecordResultAsync(IReadOnlyList<string> itemKeys, string? summary, long? tokens, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(itemKeys);
        var text = summary?.Trim() is { Length: > 0 } s ? s.Length > MaxSummary ? s[..(MaxSummary - 1)] + "…" : s : null;
        return WriteAsync((db, tx) =>
        {
            foreach (var key in itemKeys)
                if (JobIdOf(db, tx, key) is { } job)
                    Command(db, tx, """
                        INSERT INTO job_results (job, summary, tokens, items, at) VALUES ($job, $summary, $tokens, $items, $at)
                        ON CONFLICT (job) DO UPDATE SET summary = $summary, tokens = $tokens, items = $items, at = $at;
                        """, ("$job", job), ("$summary", text), ("$tokens", tokens), ("$items", itemKeys.Count), ("$at", Stamp(now))).ExecuteNonQuery();
            return true;
        }, ct);
    }

    /// <summary>Ended jobs whose asker has not acknowledged the answer, newest first: an answer nobody can take falls behind and never blocks a newer one.</summary>
    public Task<IReadOnlyList<PoolAnswer>> PendingAnswersAsync(int limit, CancellationToken ct) => Task.FromResult<IReadOnlyList<PoolAnswer>>(ReadAnswers(
        "SELECT " + AnswerColumns + AnswerFrom + "JOIN job_replies r ON r.job = j.id WHERE r.delivered_at IS NULL AND j.state IN ('finished', 'proved', 'landed', 'failed', 'cancelled') "
        + "ORDER BY j.updated_at DESC, j.id LIMIT $limit;", ("$limit", limit)));

    /// <summary>One job's answer by its id or by any of its items' keys, delivered or not: what a session that closed, or missed it, reads. Null when there is no such job.</summary>
    public Task<PoolAnswer?> AnswerAsync(string jobOrItem, CancellationToken ct) => Task.FromResult(ReadAnswers(
        "SELECT " + AnswerColumns.Replace("r.reply_to", "NULL", StringComparison.Ordinal) + AnswerFrom
        + "WHERE j.id = $id OR j.id = (SELECT job FROM job_links WHERE kind = 'item' AND value = $id);", ("$id", jobOrItem)).FirstOrDefault());

    /// <summary>The asker has the answer; false when this session never asked about this job. A repeat keeps the first time.</summary>
    public Task<bool> AcknowledgeAnswerAsync(string job, string replyTo, string via, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync((db, tx) => Command(db, tx, """
            UPDATE job_replies SET delivered_at = COALESCE(delivered_at, $at), delivered_via = COALESCE(delivered_via, $via) WHERE job = $job AND reply_to = $to;
            """, ("$job", job), ("$to", replyTo), ("$via", via), ("$at", Stamp(now))).ExecuteNonQuery() > 0, ct);

    private List<PoolAnswer> ReadAnswers(string sql, params (string, object?)[] parameters)
    {
        using var db = Connect(connection);
        using var tx = db.BeginTransaction(deferred: true);
        var answers = new List<PoolAnswer>();
        using (var cmd = Command(db, tx, sql, parameters))
        using (var r = cmd.ExecuteReader())
        {
            string? Text(int column) => r.IsDBNull(column) ? null : r.GetString(column);
            while (r.Read())
                answers.Add(new PoolAnswer(r.GetString(0), Text(1), r.GetString(2), JobMachine.Parse(r.GetString(3)), r.GetString(4), r.GetString(5), Text(6), Text(7), Text(8),
                    r.IsDBNull(9) ? null : r.GetInt64(9), r.IsDBNull(10) ? 1 : Convert.ToInt32(r.GetInt64(10), CultureInfo.InvariantCulture),
                    r.IsDBNull(13) ? 0 : r.GetInt32(13), Text(14) ?? "", Parse(r.GetString(12)), Parse(r.GetString(11)), []));
        }
        for (var i = 0; i < answers.Count; i++)
        {
            var links = new List<JobLink>();
            using var read = Command(db, tx, "SELECT kind, value, at FROM job_links WHERE job = $id ORDER BY id;", ("$id", answers[i].Job));
            using var rows = read.ExecuteReader();
            while (rows.Read())
                links.Add(new JobLink(rows.GetString(0), rows.GetString(1), Parse(rows.GetString(2))));
            answers[i] = answers[i] with { Links = links };
        }
        return answers;
    }
}
