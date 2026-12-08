using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Chargehand.Modules.Landing.Api;

/// <summary>What a lease claims: a worktree path on a host, or a branch (<c>kind</c> is <c>worktree</c> or <c>branch</c>).</summary>
public sealed record LeaseResource(string Kind, string Name, string? Host = null);

/// <summary>Who holds a lease: the session, the host it runs on and its run.</summary>
public sealed record LeaseHolder(string Session, string Host, string Run);

/// <summary>A <c>lease/v1</c> record.</summary>
public sealed record Lease(LeaseResource Resource, LeaseHolder Holder, DateTimeOffset AcquiredAt, DateTimeOffset HeartbeatAt, DateTimeOffset ExpiresAt);

/// <param name="Held">True when the caller now holds the lease.</param>
/// <param name="Current">The lease as stored after the call: the caller's, or the live holder's that refused it.</param>
public sealed record LeaseResult(bool Held, Lease Current);

/// <summary>Leases in one SQLite file (ADR 0102): a claim on a working copy, kept alive by heartbeats. A live lease is refused to anyone
/// else; an expired one is taken over. The TTL is the caller's (a starting value in the spec), so a profile can change it.</summary>
public sealed class LeaseStore : IDisposable
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS leases (
            kind TEXT NOT NULL, name TEXT NOT NULL, host TEXT NOT NULL,
            session TEXT NOT NULL, holder_host TEXT NOT NULL, run TEXT NOT NULL,
            acquired_at TEXT NOT NULL, heartbeat_at TEXT NOT NULL, expires_at TEXT NOT NULL,
            PRIMARY KEY (kind, name, host));
        """;

    private readonly string _connection;
    private readonly TimeProvider _clock;
    private readonly object _lock = new();

    private LeaseStore(string connection, TimeProvider clock)
    {
        _connection = connection;
        _clock = clock;
    }

    public static LeaseStore Open(string path, TimeProvider? clock = null)
    {
        var store = new LeaseStore($"Data Source={path};Pooling=False", clock ?? TimeProvider.System);
        using var c = store.Connect();
        Exec(c, "PRAGMA journal_mode=WAL;");
        Exec(c, Schema);
        return store;
    }

    public void Dispose()
    {
    }

    public LeaseResult Acquire(LeaseResource resource, LeaseHolder holder, TimeSpan ttl)
    {
        lock (_lock)
        {
            using var c = Connect();
            var now = _clock.GetUtcNow();
            var existing = Read(c, resource);
            if (existing is not null && existing.ExpiresAt > now && existing.Holder != holder)
                return new LeaseResult(false, existing);
            var acquired = existing is not null && existing.Holder == holder ? existing.AcquiredAt : now;
            var lease = new Lease(resource, holder, acquired, now, now + ttl);
            Write(c, lease);
            return new LeaseResult(true, lease);
        }
    }

    /// <summary>Extends the holder's lease. False when someone else holds it or there is none.</summary>
    public bool Heartbeat(LeaseResource resource, LeaseHolder holder, TimeSpan ttl)
    {
        lock (_lock)
        {
            using var c = Connect();
            if (Read(c, resource) is not { } lease || lease.Holder != holder)
                return false;
            var now = _clock.GetUtcNow();
            Write(c, lease with { HeartbeatAt = now, ExpiresAt = now + ttl });
            return true;
        }
    }

    public bool Release(LeaseResource resource, LeaseHolder holder)
    {
        lock (_lock)
        {
            using var c = Connect();
            if (Read(c, resource) is not { } lease || lease.Holder != holder)
                return false;
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM leases WHERE kind=$k AND name=$n AND host=$h";
            Bind(cmd, resource);
            cmd.ExecuteNonQuery();
            return true;
        }
    }

    public bool IsExpired(LeaseResource resource)
    {
        lock (_lock)
        {
            using var c = Connect();
            return Read(c, resource) is { } lease && lease.ExpiresAt <= _clock.GetUtcNow();
        }
    }

    /// <summary>Every lease, live or expired, oldest first (the body of <c>GET /v1/leases</c>).</summary>
    public IReadOnlyList<Lease> List()
    {
        lock (_lock)
        {
            using var c = Connect();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT kind,name,host,session,holder_host,run,acquired_at,heartbeat_at,expires_at FROM leases ORDER BY acquired_at, name";
            using var reader = cmd.ExecuteReader();
            var all = new List<Lease>();
            while (reader.Read())
                all.Add(FromRow(reader));
            return all;
        }
    }

    private SqliteConnection Connect()
    {
        var c = new SqliteConnection(_connection);
        c.Open();
        return c;
    }

    private static Lease? Read(SqliteConnection c, LeaseResource resource)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT kind,name,host,session,holder_host,run,acquired_at,heartbeat_at,expires_at FROM leases WHERE kind=$k AND name=$n AND host=$h";
        Bind(cmd, resource);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? FromRow(reader) : null;
    }

    private static void Write(SqliteConnection c, Lease lease)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO leases (kind,name,host,session,holder_host,run,acquired_at,heartbeat_at,expires_at)
            VALUES ($k,$n,$h,$s,$hh,$r,$a,$b,$e)
            ON CONFLICT (kind,name,host) DO UPDATE SET session=$s, holder_host=$hh, run=$r, acquired_at=$a, heartbeat_at=$b, expires_at=$e
            """;
        Bind(cmd, lease.Resource);
        cmd.Parameters.AddWithValue("$s", lease.Holder.Session);
        cmd.Parameters.AddWithValue("$hh", lease.Holder.Host);
        cmd.Parameters.AddWithValue("$r", lease.Holder.Run);
        cmd.Parameters.AddWithValue("$a", Text(lease.AcquiredAt));
        cmd.Parameters.AddWithValue("$b", Text(lease.HeartbeatAt));
        cmd.Parameters.AddWithValue("$e", Text(lease.ExpiresAt));
        cmd.ExecuteNonQuery();
    }

    private static void Bind(SqliteCommand cmd, LeaseResource r)
    {
        cmd.Parameters.AddWithValue("$k", r.Kind);
        cmd.Parameters.AddWithValue("$n", r.Name);
        cmd.Parameters.AddWithValue("$h", r.Host ?? "");
    }

    private static Lease FromRow(SqliteDataReader r) => new(
        new LeaseResource(r.GetString(0), r.GetString(1), r.GetString(2) is { Length: > 0 } h ? h : null),
        new LeaseHolder(r.GetString(3), r.GetString(4), r.GetString(5)),
        When(r.GetString(6)), When(r.GetString(7)), When(r.GetString(8)));

    private static string Text(DateTimeOffset t) => t.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset When(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
