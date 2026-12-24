using Microsoft.Data.Sqlite;

namespace Chargehand.Modules.Pool.Api;

/// <summary>The jobs of the pool (ADR 0113). An item's row stays the one truth about its queue state; a job follows its current item in the same transaction.</summary>
public sealed partial class SqlitePoolStore
{
    // Tables of their own, made on every open and with no version of their own: an older build ignores them, so a rollback still opens the file. The open items such a build (or one from
    // before jobs) wrote get their job here, and Project catches up with what it did to the others. A continuation such a build queued joins the job of the item it continues: that build
    // left no link, but ResolveWaitAsync ends the one and queues the other with one timestamp, in one scope, under a title made from the first.
    private const string JobsSchema = """
        CREATE TABLE IF NOT EXISTS jobs (
            id TEXT PRIMARY KEY,
            source TEXT NOT NULL,
            ask TEXT NULL,
            repository TEXT NOT NULL,
            goal TEXT NOT NULL,
            acceptance TEXT NULL,
            item_key TEXT NOT NULL UNIQUE,
            item_status TEXT NOT NULL,
            state TEXT NOT NULL,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS jobs_open ON jobs (item_key) WHERE item_status NOT IN ('done', 'cancelled');
        CREATE TABLE IF NOT EXISTS job_links (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            job TEXT NOT NULL,
            kind TEXT NOT NULL,
            value TEXT NOT NULL,
            at TEXT NOT NULL,
            UNIQUE (job, kind, value));
        CREATE UNIQUE INDEX IF NOT EXISTS job_links_item ON job_links (value) WHERE kind = 'item';
        CREATE TABLE IF NOT EXISTS job_events (
            seq INTEGER PRIMARY KEY AUTOINCREMENT,
            job TEXT NOT NULL,
            from_state TEXT NULL,
            to_state TEXT NOT NULL,
            item_key TEXT NOT NULL,
            at TEXT NOT NULL,
            published INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX IF NOT EXISTS job_events_job ON job_events (job, seq);
        CREATE INDEX IF NOT EXISTS job_events_new ON job_events (seq) WHERE published = 0;
        WITH RECURSIVE chain (job, key, depth) AS (
            SELECT id, item_key, 0 FROM jobs WHERE item_status NOT IN ('done', 'cancelled')
            UNION ALL
            SELECT chain.job, c.key, chain.depth + 1 FROM chain JOIN items w ON w.key = chain.key
                JOIN items c ON c.repository = w.repository AND c.area = w.area AND c.source = 'continuation' AND c.enqueued_at = w.done_at AND c.title = 'Continue: ' || w.title
            WHERE w.status = 'done' AND w.reason = 'waited')
        INSERT OR IGNORE INTO job_links (job, kind, value, at)
            SELECT chain.job, 'item', chain.key, i.enqueued_at FROM chain JOIN items i ON i.key = chain.key WHERE chain.depth > 0 ORDER BY chain.depth;
        UPDATE jobs SET item_key = (SELECT value FROM job_links l WHERE l.job = jobs.id AND l.kind = 'item' ORDER BY l.id DESC LIMIT 1)
            WHERE item_status NOT IN ('done', 'cancelled') AND EXISTS (SELECT 1 FROM job_links l WHERE l.job = jobs.id AND l.kind = 'item');
        INSERT OR IGNORE INTO jobs (id, source, ask, repository, goal, item_key, item_status, state, created_at, updated_at)
            SELECT 'job-' || CASE WHEN key LIKE 'p-%' THEN substr(key, 3) ELSE key END, source, CASE WHEN issue IS NULL THEN NULL ELSE repository || '#' || issue END,
                repository, title, key, 'queued', 'queued', enqueued_at, enqueued_at
            FROM items WHERE status IN ('queued', 'claimed', 'waiting') AND NOT EXISTS (SELECT 1 FROM job_links l WHERE l.kind = 'item' AND l.value = items.key);
        INSERT OR IGNORE INTO job_links (job, kind, value, at)
            SELECT id, 'item', item_key, created_at FROM jobs WHERE NOT EXISTS (SELECT 1 FROM job_links l WHERE l.kind = 'item' AND l.value = jobs.item_key);
        INSERT INTO job_events (job, to_state, item_key, at)
            SELECT id, 'queued', item_key, created_at FROM jobs WHERE NOT EXISTS (SELECT 1 FROM job_events e WHERE e.job = jobs.id);
        """ + EvidenceSchema;

    private const string JobColumns = "j.id, j.source, j.ask, j.repository, j.goal, j.acceptance, j.state, i.reason, j.created_at, j.updated_at";

    /// <summary>The job, or null when there is none with that id.</summary>
    public Task<JobEnvelope?> JobAsync(string id, CancellationToken ct)
    {
        using var db = Connect(connection);
        // One read transaction, so the state and the links are of the same moment.
        using var tx = db.BeginTransaction(deferred: true);
        return Task.FromResult(ReadJob(db, tx, id));
    }

    /// <summary>The job an item belongs to; null for an item that ended before the store kept jobs.</summary>
    public Task<JobEnvelope?> JobOfItemAsync(string itemKey, CancellationToken ct)
    {
        using var db = Connect(connection);
        using var tx = db.BeginTransaction(deferred: true);
        return Task.FromResult(JobIdOf(db, tx, itemKey) is { } id ? ReadJob(db, tx, id) : null);
    }

    /// <summary>The job's state changes, oldest first.</summary>
    public Task<IReadOnlyList<JobEvent>> JobEventsAsync(string id, CancellationToken ct)
    {
        using var db = Connect(connection);
        using var cmd = Command(db, null, "SELECT seq, job, from_state, to_state, item_key, at FROM job_events WHERE job = $id ORDER BY seq;", ("$id", id));
        return Task.FromResult<IReadOnlyList<JobEvent>>(ReadEvents(cmd));
    }

    /// <summary>State changes not yet marked by <see cref="MarkPublishedAsync"/>, oldest first.</summary>
    public Task<IReadOnlyList<JobEvent>> UnpublishedJobEventsAsync(int limit, CancellationToken ct)
    {
        using var db = Connect(connection);
        using var cmd = Command(db, null, "SELECT seq, job, from_state, to_state, item_key, at FROM job_events WHERE published = 0 ORDER BY seq LIMIT $limit;", ("$limit", limit));
        return Task.FromResult<IReadOnlyList<JobEvent>>(ReadEvents(cmd));
    }

    public Task MarkPublishedAsync(IReadOnlyList<long> seqs, CancellationToken ct) =>
        WriteAsync((db, tx) =>
        {
            foreach (var seq in seqs)
                Command(db, tx, "UPDATE job_events SET published = 1 WHERE seq = $seq;", ("$seq", seq)).ExecuteNonQuery();
            return seqs.Count;
        }, ct);

    /// <summary>Records a link and moves the job where the evidence takes it; null when it is recorded, now or before. A landing needs a proof first, and a failed or cancelled job takes neither.</summary>
    public Task<PoolRefusal?> LinkJobAsync(string id, JobLink link, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (link.Validate() is { } invalid)
            return Task.FromResult<PoolRefusal?>(invalid);
        return WriteAsync<PoolRefusal?>((db, tx) =>
        {
            // The item may have moved since the job last followed it.
            Project(db, tx, now);
            if (ReadJob(db, tx, id) is not { } job)
                return new PoolRefusal(404, "unknown_job", "no such job");
            if (link.Kind is JobLink.Proof or JobLink.Landing && job.State is JobState.Failed or JobState.Cancelled)
                return new PoolRefusal(409, "job_ended", $"the job is {JobMachine.Text(job.State)}; it takes no {link.Kind}");
            if (link.Kind == JobLink.Landing && !job.Links.Any(l => l.Kind == JobLink.Proof))
                return new PoolRefusal(409, "no_proof", "a landing is recorded after the job's proof");
            AddLink(db, tx, id, link.Kind, link.Value, now);
            Settle(db, tx, id, now);
            return null;
        }, ct);
    }

    /// <summary>A write that may change an item's status: the jobs follow before it commits.</summary>
    private Task<T> WriteAsync<T>(Func<SqliteConnection, SqliteTransaction, T> work, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync((db, tx) =>
        {
            var result = work(db, tx);
            Project(db, tx, now);
            return result;
        }, ct);

    private static string CreateJob(SqliteConnection db, SqliteTransaction tx, EnqueueRequest request, string itemKey, DateTimeOffset now)
    {
        var id = "job-" + itemKey[2..];
        var ask = request.Ask ?? (request.Issue is { } issue ? $"{request.Repository}#{issue}" : null);
        Command(db, tx, """
            INSERT INTO jobs (id, source, ask, repository, goal, acceptance, item_key, item_status, state, created_at, updated_at)
            VALUES ($id, $source, $ask, $repo, $goal, $acceptance, $item, 'queued', 'queued', $at, $at);
            """, ("$id", id), ("$source", request.Source), ("$ask", ask), ("$repo", request.Repository), ("$goal", request.Title),
            ("$acceptance", request.Acceptance), ("$item", itemKey), ("$at", Stamp(now))).ExecuteNonQuery();
        AddLink(db, tx, id, JobLink.Item, itemKey, now);
        if (request.PullRequest is { } pr)
            AddLink(db, tx, id, JobLink.PullRequest, $"{request.Repository}#{pr}", now);
        if (request.AskWords is { } words)
            AddFact(db, tx, id, JobFact.AskWords, words, now);
        AddEvent(db, tx, id, null, JobState.Queued, itemKey, now);
        return id;
    }

    /// <summary>The job goes on with <paramref name="nextKey"/> instead of <paramref name="itemKey"/>; called in the transaction that queued it.</summary>
    private static void ContinueJob(SqliteConnection db, SqliteTransaction tx, string itemKey, string nextKey, DateTimeOffset now)
    {
        if (JobIdOf(db, tx, itemKey) is not { } id)
            return;
        Command(db, tx, "UPDATE jobs SET item_key = $next WHERE id = $id;", ("$next", nextKey), ("$id", id)).ExecuteNonQuery();
        AddLink(db, tx, id, JobLink.Item, nextKey, now);
    }

    /// <summary>Moves every job whose current item changed status since the job last followed it, whichever write changed it.</summary>
    private static void Project(SqliteConnection db, SqliteTransaction tx, DateTimeOffset now)
    {
        var moved = new List<string>();
        using (var cmd = Command(db, tx, "SELECT j.id FROM jobs j JOIN items i ON i.key = j.item_key WHERE j.item_status NOT IN ('done', 'cancelled') AND i.status <> j.item_status ORDER BY i.rowid;"))
        using (var reader = cmd.ExecuteReader())
            while (reader.Read())
                moved.Add(reader.GetString(0));
        foreach (var id in moved)
            Settle(db, tx, id, now);
    }

    private static void Settle(SqliteConnection db, SqliteTransaction tx, string id, DateTimeOffset now)
    {
        string item, status;
        string? worker;
        JobState state;
        JobFacts facts;
        using (var cmd = Command(db, tx, """
            SELECT j.item_key, j.state, i.status, i.reason, i.worker,
                EXISTS (SELECT 1 FROM job_links l WHERE l.job = j.id AND l.kind = 'proof'), EXISTS (SELECT 1 FROM job_links l WHERE l.job = j.id AND l.kind = 'landing')
            FROM jobs j JOIN items i ON i.key = j.item_key WHERE j.id = $id;
            """, ("$id", id)))
        using (var reader = cmd.ExecuteReader())
        {
            if (!reader.Read())
                return;
            (item, state, status) = (reader.GetString(0), JobMachine.Parse(reader.GetString(1)), reader.GetString(2));
            worker = reader.IsDBNull(4) ? null : reader.GetString(4);
            facts = new JobFacts(ParseStatus(status), JobMachine.IsFailure(reader.IsDBNull(3) ? null : reader.GetString(3)), reader.GetInt64(5) != 0, reader.GetInt64(6) != 0);
        }
        if (worker is not null)
            AddLink(db, tx, id, JobLink.Worker, worker, now);
        while (JobMachine.Next(state, facts) is { } next)
        {
            AddEvent(db, tx, id, state, next, item, now);
            state = next;
        }
        Command(db, tx, "UPDATE jobs SET state = $state, item_status = $status, updated_at = $at WHERE id = $id AND (state <> $state OR item_status <> $status);",
            ("$state", JobMachine.Text(state)), ("$status", status), ("$at", Stamp(now)), ("$id", id)).ExecuteNonQuery();
    }

    private static void AddLink(SqliteConnection db, SqliteTransaction tx, string id, string kind, string value, DateTimeOffset now) =>
        Command(db, tx, "INSERT OR IGNORE INTO job_links (job, kind, value, at) VALUES ($job, $kind, $value, $at);",
            ("$job", id), ("$kind", kind), ("$value", value), ("$at", Stamp(now))).ExecuteNonQuery();

    private static void AddEvent(SqliteConnection db, SqliteTransaction tx, string id, JobState? from, JobState to, string item, DateTimeOffset now) =>
        Command(db, tx, "INSERT INTO job_events (job, from_state, to_state, item_key, at) VALUES ($job, $from, $to, $item, $at);",
            ("$job", id), ("$from", from is { } f ? JobMachine.Text(f) : null), ("$to", JobMachine.Text(to)), ("$item", item), ("$at", Stamp(now))).ExecuteNonQuery();

    private static string? JobIdOf(SqliteConnection db, SqliteTransaction tx, string itemKey)
    {
        using var cmd = Command(db, tx, "SELECT job FROM job_links WHERE kind = 'item' AND value = $key;", ("$key", itemKey));
        return cmd.ExecuteScalar() as string;
    }

    private static JobEnvelope? ReadJob(SqliteConnection db, SqliteTransaction tx, string id) =>
        ReadRecord(db, tx, id) is { } job ? WithEvidence(db, tx, job) : null;

    private static JobEnvelope? ReadRecord(SqliteConnection db, SqliteTransaction tx, string id)
    {
        var links = new List<JobLink>();
        using (var read = Command(db, tx, "SELECT kind, value, at FROM job_links WHERE job = $id ORDER BY id;", ("$id", id)))
        using (var rows = read.ExecuteReader())
            while (rows.Read())
                links.Add(new JobLink(rows.GetString(0), rows.GetString(1), Parse(rows.GetString(2))));
        using var cmd = Command(db, tx, $"SELECT {JobColumns} FROM jobs j LEFT JOIN items i ON i.key = j.item_key WHERE j.id = $id;", ("$id", id));
        using var r = cmd.ExecuteReader();
        string? Text(int column) => r.IsDBNull(column) ? null : r.GetString(column);
        return r.Read()
            ? new JobEnvelope(r.GetString(0), r.GetString(1), Text(2), r.GetString(3), r.GetString(4), Text(5), JobMachine.Parse(r.GetString(6)), Text(7), Parse(r.GetString(8)), Parse(r.GetString(9)), links)
            : null;
    }

    private static List<JobEvent> ReadEvents(SqliteCommand cmd)
    {
        using var r = cmd.ExecuteReader();
        var events = new List<JobEvent>();
        while (r.Read())
            events.Add(new JobEvent(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : JobMachine.Parse(r.GetString(2)), JobMachine.Parse(r.GetString(3)), r.GetString(4), Parse(r.GetString(5))));
        return events;
    }
}
