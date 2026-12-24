namespace Chargehand.Modules.Pool.Api;

/// <summary>Where an item's work can be read: the run that carried it and the pull request (<c>owner/name#number</c>) it opened; null for none.</summary>
public sealed record PoolItemLinks(string? Run, string? PullRequest);

public sealed partial class SqlitePoolStore
{
    /// <summary>The run and pull request of each claimed item and each item finished since <paramref name="doneSince"/>, by item key, in one read. A job's later attempts have their own item, so a finished
    /// item keeps the links written before it ended.</summary>
    public Task<IReadOnlyDictionary<string, PoolItemLinks>> LinksAsync(DateTimeOffset doneSince, CancellationToken ct)
    {
        using var db = Connect(connection);
        using var cmd = Command(db, null, """
            SELECT i.key, l.kind, l.value FROM items i
            JOIN job_links own ON own.kind = 'item' AND own.value = i.key
            JOIN job_links l ON l.job = own.job AND l.kind IN ('run', 'pull_request')
            WHERE (i.status = 'claimed' AND l.at >= i.claimed_at)
               OR (i.status = 'done' AND i.done_at >= $since AND l.at <= i.done_at AND (i.claimed_at IS NULL OR l.at >= i.claimed_at))
            ORDER BY l.id;
            """, ("$since", Stamp(doneSince)));
        using var reader = cmd.ExecuteReader();
        Dictionary<string, PoolItemLinks> found = new(StringComparer.Ordinal);
        while (reader.Read())
        {
            var links = found.GetValueOrDefault(reader.GetString(0)) ?? new PoolItemLinks(null, null);
            found[reader.GetString(0)] = reader.GetString(1) == JobLink.Run ? links with { Run = reader.GetString(2) } : links with { PullRequest = reader.GetString(2) };
        }
        return Task.FromResult<IReadOnlyDictionary<string, PoolItemLinks>>(found);
    }
}
