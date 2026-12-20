using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Chargehand.Modules.Pool.Api;

public sealed partial class SqlitePoolStore
{
    // Version 6: how many times a worker claimed the item (a refusal by the starter does not count), so the sweep can tell an item nobody started from one a worker left half done.
    // The status column is text, so the new status 'cancelled' needs no change; the version bump keeps an older build from reading a status it cannot parse.
    private const string AddClaims = "ALTER TABLE items ADD COLUMN claims INTEGER NOT NULL DEFAULT 0; UPDATE items SET claims = 1 WHERE status <> 'queued' OR reason IN ('lost', 'ceiling');";

    /// <summary>Raises the file to <see cref="Version"/> in one write transaction. The version is read again inside it: two processes opening the same old file both saw the old version,
    /// and the second must find the first's work done instead of running the ALTERs again (a duplicate column fails the open).</summary>
    private static void Migrate(SqliteConnection db)
    {
        Execute(db, "BEGIN IMMEDIATE;");
        try
        {
            var version = Convert.ToInt32(Scalar(db, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
            if (version < Version)
                Execute(db, Schema + WaitsSchema + ControlSchema + (version < 2 ? AddIssueAndSize : "") + (version < 4 ? AddDoor : "") + (version < 5 ? AddKind : "") + (version < 6 ? AddClaims : "") + $"PRAGMA user_version={Version};");
            Execute(db, "COMMIT;");
        }
        catch
        {
            Execute(db, "ROLLBACK;");
            throw;
        }
    }
}
