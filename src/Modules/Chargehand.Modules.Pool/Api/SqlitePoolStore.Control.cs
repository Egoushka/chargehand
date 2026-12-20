using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Chargehand.Modules.Pool.Api;

/// <summary>The owner's standing settings of the pool: no new worker while <see cref="Paused"/>; <see cref="RationPercent"/> caps the live workers at that share of the host's cores
/// (null = auto: no cap beyond the capacity check, which derives its room from the live host).</summary>
public sealed record PoolControl(bool Paused, int? RationPercent);

/// <summary>One owner change: who, when, which setting, and the value before and after (null where the setting had none).</summary>
public sealed record PoolControlChange(DateTimeOffset At, string Who, string Field, string? Old, string? New);

public sealed partial class SqlitePoolStore
{
    /// <summary>The reason a queued item carries while the owner holds its area.</summary>
    public const string OwnerHeldReason = "held by owner";

    // Version 7: the owner's control. One settings row, the held areas, and a log of every change with the old value.
    private const string ControlSchema = """
        CREATE TABLE IF NOT EXISTS control (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            paused INTEGER NOT NULL DEFAULT 0,
            ration_percent INTEGER NULL);
        INSERT OR IGNORE INTO control (id) VALUES (1);
        CREATE TABLE IF NOT EXISTS holds (
            repository TEXT NOT NULL,
            area TEXT NOT NULL,
            PRIMARY KEY (repository, area));
        CREATE TABLE IF NOT EXISTS control_log (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            at TEXT NOT NULL,
            who TEXT NOT NULL,
            field TEXT NOT NULL,
            old TEXT NULL,
            new TEXT NULL);
        CREATE TRIGGER IF NOT EXISTS items_into_held_area AFTER INSERT ON items
        WHEN NEW.status = 'queued' AND NEW.kind IS NULL AND EXISTS (SELECT 1 FROM holds h WHERE h.repository = NEW.repository AND h.area = NEW.area)
        BEGIN
            UPDATE items SET reason = 'held by owner' WHERE key = NEW.key;
        END;
        """;

    private const string NotHeld = "NOT EXISTS (SELECT 1 FROM holds h WHERE h.repository = items.repository AND h.area = items.area)";

    public Task<PoolControl> ControlAsync(CancellationToken ct)
    {
        using var db = Connect(connection);
        return Task.FromResult(ReadControl(db, null));
    }

    /// <summary>Sets the pause and, when <paramref name="setRation"/>, the ration (null = auto). A value that does not change writes nothing and logs nothing.</summary>
    public Task<PoolControl> SetControlAsync(bool? paused, bool setRation, int? ration, string who, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync((db, tx) =>
        {
            var current = ReadControl(db, tx);
            if (paused is { } p && p != current.Paused)
            {
                Update(db, tx, "paused = $v", p ? 1 : 0);
                Log(db, tx, now, who, "paused", Flag(current.Paused), Flag(p));
            }
            if (setRation && ration != current.RationPercent)
            {
                Update(db, tx, "ration_percent = $v", ration);
                Log(db, tx, now, who, "ration_percent", Text(current.RationPercent), Text(ration));
            }
            return ReadControl(db, tx);
        }, ct);

    /// <summary>Holds an area of a repository: its queued items stay out of the line and say <see cref="OwnerHeldReason"/>. False when the area has no queued item.</summary>
    public Task<bool> HoldScopeAsync(PoolScope scope, string who, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync((db, tx) =>
        {
            if (!HasQueued(db, tx, scope))
                return false;
            using (var add = Command(db, tx, "INSERT OR IGNORE INTO holds (repository, area) VALUES ($repo, $area);", ("$repo", scope.Repository), ("$area", scope.Area)))
            {
                if (add.ExecuteNonQuery() == 0)
                    return true;
            }
            using var mark = Command(db, tx, "UPDATE items SET reason = $reason WHERE repository = $repo AND area = $area AND status = 'queued' AND kind IS NULL;",
                ("$reason", OwnerHeldReason), ("$repo", scope.Repository), ("$area", scope.Area));
            mark.ExecuteNonQuery();
            Log(db, tx, now, who, $"hold {scope.Repository}/{scope.Area}", "released", "held");
            return true;
        }, ct);

    /// <summary>Lifts the hold, even when every item of the area has since been cancelled, so a hold never outlives what it held; the next tick gives the items their real reason.
    /// False only when the area has neither a hold nor a queued item.</summary>
    public Task<bool> ReleaseScopeAsync(PoolScope scope, string who, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync((db, tx) =>
        {
            var queued = HasQueued(db, tx, scope);
            using var remove = Command(db, tx, "DELETE FROM holds WHERE repository = $repo AND area = $area;", ("$repo", scope.Repository), ("$area", scope.Area));
            if (remove.ExecuteNonQuery() == 0)
                return queued;
            using var clear = Command(db, tx, "UPDATE items SET reason = NULL WHERE repository = $repo AND area = $area AND status = 'queued' AND reason = $reason;",
                ("$repo", scope.Repository), ("$area", scope.Area), ("$reason", OwnerHeldReason));
            clear.ExecuteNonQuery();
            Log(db, tx, now, who, $"hold {scope.Repository}/{scope.Area}", "held", "released");
            return true;
        }, ct);

    public Task<IReadOnlyList<PoolScope>> HeldScopesAsync(CancellationToken ct)
    {
        using var db = Connect(connection);
        using var cmd = Command(db, null, "SELECT repository, area FROM holds ORDER BY repository, area;");
        using var reader = cmd.ExecuteReader();
        var held = new List<PoolScope>();
        while (reader.Read())
            held.Add(new PoolScope(reader.GetString(0), reader.GetString(1)));
        return Task.FromResult<IReadOnlyList<PoolScope>>(held);
    }

    /// <summary>Sets the priority of every queued item of the area; the count changed (0 = no queued item there).</summary>
    public Task<int> SetScopePriorityAsync(PoolScope scope, int priority, string who, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync((db, tx) =>
        {
            var old = Scalar(db, tx, "SELECT MAX(priority) FROM items WHERE repository = $repo AND area = $area AND status = 'queued';", ("$repo", scope.Repository), ("$area", scope.Area));
            using var set = Command(db, tx, "UPDATE items SET priority = $p WHERE repository = $repo AND area = $area AND status = 'queued';",
                ("$p", priority), ("$repo", scope.Repository), ("$area", scope.Area));
            var changed = set.ExecuteNonQuery();
            if (changed > 0)
                Log(db, tx, now, who, $"priority {scope.Repository}/{scope.Area}", Convert.ToString(old, CultureInfo.InvariantCulture), priority.ToString(CultureInfo.InvariantCulture));
            return changed;
        }, ct);

    /// <summary>Sets one queued item's priority; false when the item is unknown or no longer queued.</summary>
    public Task<bool> SetItemPriorityAsync(string key, int priority, string who, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync((db, tx) =>
        {
            var old = Scalar(db, tx, "SELECT priority FROM items WHERE key = $key AND status = 'queued';", ("$key", key));
            if (old is null)
                return false;
            using var set = Command(db, tx, "UPDATE items SET priority = $p WHERE key = $key;", ("$p", priority), ("$key", key));
            set.ExecuteNonQuery();
            Log(db, tx, now, who, $"priority {key}", Convert.ToString(old, CultureInfo.InvariantCulture), priority.ToString(CultureInfo.InvariantCulture));
            return true;
        }, ct);

    /// <summary>The newest changes first.</summary>
    public Task<IReadOnlyList<PoolControlChange>> ControlLogAsync(int limit, CancellationToken ct)
    {
        using var db = Connect(connection);
        using var cmd = Command(db, null, "SELECT at, who, field, old, new FROM control_log ORDER BY id DESC LIMIT $limit;", ("$limit", limit));
        using var reader = cmd.ExecuteReader();
        var log = new List<PoolControlChange>();
        while (reader.Read())
            log.Add(new PoolControlChange(Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4)));
        return Task.FromResult<IReadOnlyList<PoolControlChange>>(log);
    }

    private static PoolControl ReadControl(SqliteConnection db, SqliteTransaction? tx)
    {
        using var cmd = Command(db, tx, "SELECT paused, ration_percent FROM control WHERE id = 1;");
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? new PoolControl(reader.GetInt64(0) != 0, reader.IsDBNull(1) ? null : (int)reader.GetInt64(1)) : new PoolControl(false, null);
    }

    private static void Update(SqliteConnection db, SqliteTransaction tx, string set, object? value)
    {
        using var cmd = Command(db, tx, $"UPDATE control SET {set} WHERE id = 1;", ("$v", value));
        cmd.ExecuteNonQuery();
    }

    private static void Log(SqliteConnection db, SqliteTransaction tx, DateTimeOffset now, string who, string field, string? old, string? value)
    {
        using var cmd = Command(db, tx, "INSERT INTO control_log (at, who, field, old, new) VALUES ($at, $who, $field, $old, $new);",
            ("$at", Stamp(now)), ("$who", who), ("$field", field), ("$old", old), ("$new", value));
        cmd.ExecuteNonQuery();
    }

    /// <summary>True when the area has a queued item.</summary>
    public Task<bool> HasQueuedAsync(PoolScope scope, CancellationToken ct) =>
        WriteAsync((db, tx) => HasQueued(db, tx, scope), ct);

    private static bool HasQueued(SqliteConnection db, SqliteTransaction tx, PoolScope scope) =>
        Scalar(db, tx, "SELECT 1 FROM items WHERE repository = $repo AND area = $area AND status = 'queued' LIMIT 1;", ("$repo", scope.Repository), ("$area", scope.Area)) is not null;

    private static object? Scalar(SqliteConnection db, SqliteTransaction tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(db, tx, sql, args);
        var value = cmd.ExecuteScalar();
        return value is DBNull ? null : value;
    }

    private static string Flag(bool on) => on ? "paused" : "running";

    private static string Text(int? ration) => ration is { } r ? r.ToString(CultureInfo.InvariantCulture) + "%" : "auto";
}
