using Microsoft.Data.Sqlite;

namespace Chargehand.Modules.Pool.Api;

/// <summary>The facts and checks of a job (ADR 0113). "Seen" is worked out from them on every read and never written, so <c>jobs.state</c> holds only what an older build can read.</summary>
public sealed partial class SqlitePoolStore
{
    // Like the job tables: no version of their own, so an older build ignores them.
    private const string EvidenceSchema = """
        CREATE TABLE IF NOT EXISTS job_facts (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            job TEXT NOT NULL,
            kind TEXT NOT NULL,
            value TEXT NOT NULL,
            at TEXT NOT NULL,
            UNIQUE (job, kind, value));
        CREATE TABLE IF NOT EXISTS job_checks (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            job TEXT NOT NULL,
            what TEXT NOT NULL,
            live_version TEXT NOT NULL,
            command TEXT NULL,
            exit_code INTEGER NULL,
            url TEXT NULL,
            status INTEGER NULL,
            picture TEXT NULL,
            passed INTEGER NULL,
            at TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS job_checks_job ON job_checks (job, id);
        CREATE INDEX IF NOT EXISTS jobs_created ON jobs (created_at);
        CREATE INDEX IF NOT EXISTS jobs_updated ON jobs (updated_at);
        """;

    public Task<PoolRefusal?> RecordFactsAsync(string id, IReadOnlyList<JobFact> facts, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var invalid = facts.Count == 0 ? JobText.Invalid("give at least one fact") : facts.Select(f => f.Validate()).FirstOrDefault(r => r is not null);
        if (invalid is not null)
            return Task.FromResult<PoolRefusal?>(invalid);
        return WriteAsync<PoolRefusal?>((db, tx) =>
        {
            if (!Touch(db, tx, id, now))
                return UnknownJob;
            foreach (var fact in facts)
                AddFact(db, tx, id, fact.Kind, fact.Value, now);
            return null;
        }, ct);
    }

    public Task<PoolRefusal?> RecordCheckAsync(string id, JobCheck check, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(check);
        if (check.Validate() is { } invalid)
            return Task.FromResult<PoolRefusal?>(invalid);
        return WriteAsync<PoolRefusal?>((db, tx) =>
        {
            if (!Touch(db, tx, id, now))
                return UnknownJob;
            Command(db, tx, """
                INSERT INTO job_checks (job, what, live_version, command, exit_code, url, status, picture, passed, at)
                VALUES ($job, $what, $version, $command, $exit, $url, $status, $picture, $passed, $at);
                """, ("$job", id), ("$what", check.What), ("$version", check.LiveVersion), ("$command", check.Command), ("$exit", check.ExitCode),
                ("$url", check.Url), ("$status", check.Status), ("$picture", check.Picture), ("$passed", check.Passed), ("$at", Stamp(now))).ExecuteNonQuery();
            return null;
        }, ct);
    }

    public Task<IReadOnlyList<JobEnvelope>?> JobsAsync(int limit, string? before, CancellationToken ct)
    {
        using var db = Connect(connection);
        using var tx = db.BeginTransaction(deferred: true);
        if (before is not null && ReadRecord(db, tx, before) is null)
            return Task.FromResult<IReadOnlyList<JobEnvelope>?>(null);
        using var cmd = Command(db, tx, """
            SELECT id FROM jobs WHERE $before IS NULL OR (created_at, rowid) < (SELECT created_at, rowid FROM jobs WHERE id = $before)
            ORDER BY created_at DESC, rowid DESC LIMIT $limit;
            """, ("$before", before), ("$limit", limit));
        return Task.FromResult<IReadOnlyList<JobEnvelope>?>(ReadJobs(db, tx, cmd));
    }

    public Task<IReadOnlyList<JobEnvelope>> EndedJobsAsync(int limit, CancellationToken ct)
    {
        using var db = Connect(connection);
        using var tx = db.BeginTransaction(deferred: true);
        using var cmd = Command(db, tx, "SELECT id FROM jobs WHERE state NOT IN ('queued', 'running', 'waiting_event') ORDER BY updated_at DESC, rowid DESC LIMIT $limit;", ("$limit", limit));
        return Task.FromResult<IReadOnlyList<JobEnvelope>>(ReadJobs(db, tx, cmd));
    }

    private static PoolRefusal UnknownJob => new(404, "unknown_job", "no such job");

    private static List<JobEnvelope> ReadJobs(SqliteConnection db, SqliteTransaction tx, SqliteCommand ids)
    {
        var found = new List<string>();
        using (var reader = ids.ExecuteReader())
            while (reader.Read())
                found.Add(reader.GetString(0));
        return found.Select(id => ReadJob(db, tx, id)!).ToList();
    }

    private static bool Touch(SqliteConnection db, SqliteTransaction tx, string id, DateTimeOffset now) =>
        Command(db, tx, "UPDATE jobs SET updated_at = $at WHERE id = $id;", ("$at", Stamp(now)), ("$id", id)).ExecuteNonQuery() > 0;

    // Replaced, not ignored: a value recorded again is the latest again (version v1, v2, then v1 after a rollback).
    private static void AddFact(SqliteConnection db, SqliteTransaction tx, string id, string kind, string value, DateTimeOffset now) =>
        Command(db, tx, "INSERT OR REPLACE INTO job_facts (job, kind, value, at) VALUES ($job, $kind, $value, $at);",
            ("$job", id), ("$kind", kind), ("$value", value), ("$at", Stamp(now))).ExecuteNonQuery();

    private static JobEnvelope WithEvidence(SqliteConnection db, SqliteTransaction tx, JobEnvelope job)
    {
        var facts = new List<JobFact>();
        using (var cmd = Command(db, tx, "SELECT kind, value, at FROM job_facts WHERE job = $id ORDER BY id;", ("$id", job.Id)))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
                facts.Add(new JobFact(r.GetString(0), r.GetString(1), Parse(r.GetString(2))));
        var read = job with { Facts = facts, Checks = ReadChecks(db, tx, job.Id) };
        var seen = read.State == JobState.Landed && JobMachine.Deciding(read.Checks, read.Fact(JobFact.Version)) is { Ok: true };
        return seen ? read with { State = JobState.Seen } : read;
    }

    private static List<JobCheck> ReadChecks(SqliteConnection db, SqliteTransaction tx, string id)
    {
        using var cmd = Command(db, tx, "SELECT what, live_version, command, exit_code, url, status, picture, passed, at FROM job_checks WHERE job = $id ORDER BY id;", ("$id", id));
        using var r = cmd.ExecuteReader();
        var checks = new List<JobCheck>();
        string? Text(int column) => r.IsDBNull(column) ? null : r.GetString(column);
        int? Number(int column) => r.IsDBNull(column) ? null : r.GetInt32(column);
        while (r.Read())
            checks.Add(new JobCheck(r.GetString(0), r.GetString(1))
            {
                Command = Text(2),
                ExitCode = Number(3),
                Url = Text(4),
                Status = Number(5),
                Picture = Text(6),
                Passed = r.IsDBNull(7) ? null : r.GetInt64(7) != 0,
                At = Parse(r.GetString(8)),
            });
        return checks;
    }
}
