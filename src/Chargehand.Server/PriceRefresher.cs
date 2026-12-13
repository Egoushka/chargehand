using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Chargehand.Modules.Ledger.Api;
using Microsoft.Extensions.Hosting;

namespace Chargehand.Server;

/// <summary>Where the price datasheet is read from and where the last good copy is kept.</summary>
/// <param name="Url">A LiteLLM-format datasheet (see <see cref="PriceDatasheet"/>).</param>
/// <param name="Directory">Holds <c>prices.json</c> (the refreshed rows) and <c>prices-refresh.json</c> (the schedule); both survive a restart.</param>
public sealed record PriceRefreshSettings(string Url, string Directory);

/// <summary>
/// Keeps <see cref="PriceCatalog.Shipped"/> current (ADR 0110, amendment): restores the last good copy at start, fetches the datasheet when the
/// schedule says so (<see cref="PriceRefreshSchedule"/>), and applies it. A fetch that fails or does not parse leaves the previous rows in force and says so
/// on the log; a row the datasheet no longer lists keeps its last known price and its old <c>as_of</c>, so a refresh only adds or changes.
/// </summary>
public sealed class PriceRefresher(PriceCatalog catalog, PriceRefreshSettings settings, HttpClient http, Action<string> log, TimeProvider? clock = null) : BackgroundService
{
    /// <summary>The public LiteLLM-format datasheet Bifrost republishes; each row carries the vendor page its price came from.</summary>
    public const string DefaultDatasheet = "https://getbifrost.ai/datasheet";

    /// <summary>One client for the process; the time a fetch may take is the caller's token, not a number here.</summary>
    internal static readonly HttpClient Http = Client();

    private static HttpClient Client()
    {
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("chargehand-price-refresh");
        return c;
    }

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private string RowsFile => Path.Combine(settings.Directory, "prices.json");
    private string StateFile => Path.Combine(settings.Directory, "prices-refresh.json");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        catalog.Unknown += id => log($"price-refresh: no price for model '{Clean(id)}': its cost is unknown, not free");
        var (state, due) = Restore();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var wait = due - _clock.GetUtcNow();
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, _clock, stoppingToken).ConfigureAwait(false);
                (state, due) = await RefreshOnceAsync(state, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One fetch and apply; returns the schedule after it. Internal so the tests can drive it with a fake clock and handler.</summary>
    internal async Task<(PriceRefreshState? State, DateTimeOffset Due)> RefreshOnceAsync(PriceRefreshState? state, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var now = _clock.GetUtcNow();
        IReadOnlyList<PriceChange> changes;
        try
        {
            // A fetch may take as long as the schedule's own wait, and a failure doubles that wait, so a slow source is given more time each try.
            // The first fetch has nothing to be measured by.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (state is not null)
                limit.CancelAfter(state.Wait);
            var body = await http.GetStringAsync(settings.Url, limit.Token).ConfigureAwait(false);
            var fresh = PriceDatasheet.Parse(body, now.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            if (fresh.Count == 0)
                throw new InvalidDataException("the datasheet lists no priced model");
            var held = fresh.Where(catalog.WouldZero).ToList();
            foreach (var h in held)
                log($"price-held: {Clean(h.Id)} is priced 0 in the datasheet; its previous price stays (a zero is not a price)");
            var usable = fresh.Except(held).ToList();
            var kept = catalog.Refreshed.Where(r => usable.All(f => !string.Equals(f.Id, r.Id, StringComparison.OrdinalIgnoreCase)));
            changes = catalog.Refresh([.. usable, .. kept], now);
            Report(changes, usable.Count);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // The previous rows stay in force. A failure counts as "nothing changed", so the wait doubles: a source that is down is not hammered and not given up on.
            var next = PriceRefreshSchedule.Next(state, false, now, Stopwatch.GetElapsedTime(started));
            log($"price-refresh: kept the previous prices ({(catalog.RefreshedAt is { } at ? $"from {at:u}" : "the shipped seed only")}), next try in {next.Wait}: {e.GetType().Name}: {Clean(e.Message)}");
            Save(next, now + next.Wait, rows: false);
            return (next, now + next.Wait);
        }
        var after = PriceRefreshSchedule.Next(state, changes.Count > 0, now, Stopwatch.GetElapsedTime(started));
        Save(after, now + after.Wait, rows: true);
        return (after, now + after.Wait);
    }

    private void Save(PriceRefreshState state, DateTimeOffset due, bool rows)
    {
        try
        {
            Directory.CreateDirectory(settings.Directory);
            if (rows)
                Replace(RowsFile, catalog.RefreshedJson());
            SaveState(state, due);
        }
        catch (Exception e)
        {
            log($"price-refresh: the prices are in force but could not be saved ({e.GetType().Name}): a restart will fetch again");
        }
    }

    /// <summary>A model id or message comes from outside: no control character reaches the log, so no line can be forged.</summary>
    private static string Clean(string text) => string.Concat(text.Where(c => !char.IsControl(c)));

    private void Report(IReadOnlyList<PriceChange> changes, int rows)
    {
        var added = changes.Count(c => c.Old is null);
        log($"price-refresh: {rows} priced models read, {added} new, {changes.Count - added} changed");
        foreach (var c in changes.Where(c => c.Old is not null))
            log($"price-changed: {Clean(c.Id)} input {c.Old!.Input}->{c.New.Input} output {c.Old.Output}->{c.New.Output} cache_read {c.Old.CacheRead}->{c.New.CacheRead} (USD per million tokens)");
    }

    /// <summary>Loads the last good copy and the schedule saved with it; no copy: fetch now.</summary>
    internal (PriceRefreshState? State, DateTimeOffset Due) Restore()
    {
        try
        {
            if (File.Exists(RowsFile))
            {
                var rows = PriceCatalog.ReadSourced(File.ReadAllText(RowsFile), out var at);
                catalog.Refresh(rows, at ?? _clock.GetUtcNow());
                log($"price-refresh: restored {rows.Count} prices from {at:u}");
            }
            if (File.Exists(StateFile))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(StateFile));
                var r = doc.RootElement;
                var state = new PriceRefreshState(TimeSpan.Parse(r.GetProperty("wait").GetString()!, CultureInfo.InvariantCulture), Date(r, "last_change_at"),
                    r.TryGetProperty("change_gap", out var g) && g.ValueKind == JsonValueKind.String ? TimeSpan.Parse(g.GetString()!, CultureInfo.InvariantCulture) : null);
                return (state, Date(r, "next_due") ?? _clock.GetUtcNow());
            }
        }
        catch (Exception e)
        {
            log($"price-refresh: the saved copy is unreadable, fetching afresh: {e.Message}");
        }
        return (null, _clock.GetUtcNow());
    }

    private static DateTimeOffset? Date(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? DateTimeOffset.Parse(v.GetString()!, CultureInfo.InvariantCulture) : null;

    private void SaveState(PriceRefreshState s, DateTimeOffset due)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("wait", s.Wait.ToString("c", CultureInfo.InvariantCulture));
            if (s.LastChangeAt is { } l)
                w.WriteString("last_change_at", l.ToString("O", CultureInfo.InvariantCulture));
            if (s.ChangeGap is { } g)
                w.WriteString("change_gap", g.ToString("c", CultureInfo.InvariantCulture));
            w.WriteString("next_due", due.ToString("O", CultureInfo.InvariantCulture));
            w.WriteEndObject();
        }
        Replace(StateFile, System.Text.Encoding.UTF8.GetString(ms.ToArray()));
    }

    private static void Replace(string path, string text)
    {
        var tmp = path + ".new";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }
}
