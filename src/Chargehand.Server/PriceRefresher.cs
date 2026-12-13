using System.Diagnostics;
using System.Globalization;
using System.Text;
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
/// schedule says so (<see cref="PriceRefreshSchedule"/>), and applies it. A fetch that fails, times out, is too large or does not parse leaves the
/// previous rows in force and says so on the log; a row the datasheet no longer lists keeps its last known price and its old <c>as_of</c>, so a refresh
/// only adds or changes. Nothing a datasheet says can stop the host: every failure of a fetch is caught here.
/// </summary>
public sealed class PriceRefresher(PriceCatalog catalog, PriceRefreshSettings settings, HttpClient http, Action<string> log, TimeProvider? clock = null) : BackgroundService
{
    /// <summary>The public LiteLLM-format datasheet Bifrost republishes; each row carries the vendor page its price came from.</summary>
    public const string DefaultDatasheet = "https://getbifrost.ai/datasheet";

    /// <summary>One client for the process; how long a fetch may take is the schedule's, not a number here.</summary>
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
        void Announce(string id) => log($"price-refresh: no price for model '{Clean(id)}': its cost is unknown, not free");
        catalog.Unknown += Announce;
        try
        {
            var (state, due) = Restore();
            while (!stoppingToken.IsCancellationRequested)
            {
                // A timer takes a bounded wait: a longer one is taken in slices.
                for (var wait = due - _clock.GetUtcNow(); wait > TimeSpan.Zero; wait = due - _clock.GetUtcNow())
                    await Task.Delay(wait < PriceRefreshSchedule.Limit ? wait : PriceRefreshSchedule.Limit, _clock, stoppingToken).ConfigureAwait(false);
                (state, due) = await RefreshOnceAsync(state, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            catalog.Unknown -= Announce;
        }
    }

    /// <summary>One fetch and apply; returns the schedule after it. Internal so the tests can drive it with a fake clock and handler.</summary>
    internal async Task<(PriceRefreshState? State, DateTimeOffset Due)> RefreshOnceAsync(PriceRefreshState? state, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var now = _clock.GetUtcNow();
        IReadOnlyList<PriceChange> changes;
        long bytes;
        try
        {
            if (state is null)
                log($"price-refresh: first fetch from {new Uri(settings.Url).Host}");
            // How long a fetch may take is derived from the delay just waited (PriceRefreshSchedule.Timeout); the first fetch is bounded only by the platform limit.
            using var timeout = new CancellationTokenSource(PriceRefreshSchedule.Timeout(state), _clock);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            string body;
            (body, bytes) = await FetchAsync(state, limit.Token).ConfigureAwait(false);
            var fresh = PriceDatasheet.Parse(body, now.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            if (fresh.Count == 0)
                throw new InvalidDataException("the datasheet lists no priced model");
            var held = fresh.Where(catalog.WouldZero).ToList();
            foreach (var h in held)
                log($"price-held: {Clean(h.Id)} is free in the datasheet; no price is taken from it (a free model is stated by an operator, not assumed)");
            var usable = fresh.Except(held).ToList();
            var kept = catalog.Refreshed.Where(r => usable.All(f => !string.Equals(f.Id, r.Id, StringComparison.OrdinalIgnoreCase)));
            changes = catalog.Refresh([.. usable, .. kept], now);
            Report(changes, usable.Count);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // The previous rows stay in force; the rhythm is kept and the delay doubles, so a source that is down is not hammered and not given up on.
            var failed = PriceRefreshSchedule.Failed(state, Stopwatch.GetElapsedTime(started));
            var delay = PriceRefreshSchedule.Delay(failed);
            log($"price-refresh: kept the previous prices ({(catalog.RefreshedAt is { } at ? $"from {at:u}" : "the shipped seed only")}), next try in {delay}: {e.GetType().Name}: {Clean(e.Message)}");
            Save(failed, now + delay, rows: false);
            return (failed, now + delay);
        }
        var after = PriceRefreshSchedule.Next(state, changes.Count > 0, now, Stopwatch.GetElapsedTime(started)) with { BodyBytes = bytes };
        var next = now + PriceRefreshSchedule.Delay(after);
        Save(after, next, rows: true);
        return (after, next);
    }

    /// <summary>Reads the body whole but never past what the last good body makes plausible (doubled per failure in a row), or half the memory the process may use.</summary>
    private async Task<(string Body, long Bytes)> FetchAsync(PriceRefreshState? state, CancellationToken token)
    {
        using var response = await http.GetAsync(settings.Url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var cap = Cap(state);
        if (response.Content.Headers.ContentLength is { } declared && declared > cap)
            throw new InvalidDataException($"the datasheet declares {declared} bytes, over the {cap} this fetch may read");
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > cap)
                throw new InvalidDataException($"the datasheet is over the {cap} bytes this fetch may read");
            buffer.Write(chunk, 0, read);
        }
        return (Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length), buffer.Length);
    }

    private static long Cap(PriceRefreshState? state)
    {
        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var ceiling = memory > 0 ? memory / 2 : long.MaxValue;
        if (state?.BodyBytes is not { } last)
            return ceiling;
        var cap = last;
        for (var i = 0; i <= state.Failures && cap < ceiling; i++)
            cap = cap > long.MaxValue / 2 ? long.MaxValue : cap * 2;
        return Math.Min(cap, ceiling);
    }

    private void Report(IReadOnlyList<PriceChange> changes, int rows)
    {
        var added = changes.Count(c => c.Old is null);
        log($"price-refresh: {rows} priced models read, {added} new, {changes.Count - added} changed");
        foreach (var c in changes.Where(c => c.Old is not null))
            log($"price-changed: {Clean(c.Id)} input {c.Old!.Input}->{c.New.Input} output {c.Old.Output}->{c.New.Output} cache_read {c.Old.CacheRead}->{c.New.CacheRead} (USD per million tokens)");
    }

    /// <summary>Loads the last good copy and the schedule saved with it; no copy, or a schedule no timer could keep: fetch now.</summary>
    internal (PriceRefreshState? State, DateTimeOffset Due) Restore()
    {
        var now = _clock.GetUtcNow();
        try
        {
            if (File.Exists(RowsFile))
            {
                var read = PriceCatalog.ReadSourced(File.ReadAllText(RowsFile), out var at);
                // A saved row meets the same tests as a fetched one: a file that was damaged or edited cannot make a model free.
                var rows = read.Where(r => !catalog.WouldZero(r)).ToList();
                catalog.Refresh(rows, at ?? now);
                log($"price-refresh: restored {rows.Count} prices from {at:u}");
            }
        }
        catch (Exception e)
        {
            log($"price-refresh: the saved prices are unreadable, fetching afresh: {Clean(e.Message)}");
            return (null, now);
        }
        try
        {
            if (File.Exists(StateFile) && ReadState(File.ReadAllText(StateFile)) is var (state, due)
                && state.Wait > TimeSpan.Zero && state.Wait <= PriceRefreshSchedule.Limit && due - now <= PriceRefreshSchedule.Limit
                && state.Failures >= 0 && state.BodyBytes is null or > 0)
                return (state, due);
        }
        catch (Exception e)
        {
            log($"price-refresh: the saved schedule is unreadable, starting it afresh: {Clean(e.Message)}");
        }
        return (null, now);
    }

    private static (PriceRefreshState State, DateTimeOffset Due) ReadState(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var state = new PriceRefreshState(Span(r, "wait") ?? throw new InvalidDataException("no wait"), Date(r, "last_change_at"), Span(r, "change_gap"), Date(r, "last_fetch_at"),
            r.TryGetProperty("failures", out var f) && f.ValueKind == JsonValueKind.Number ? f.GetInt32() : 0,
            r.TryGetProperty("body_bytes", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetInt64() : null);
        return (state, Date(r, "next_due") ?? throw new InvalidDataException("no next_due"));
    }

    private static DateTimeOffset? Date(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? DateTimeOffset.Parse(v.GetString()!, CultureInfo.InvariantCulture) : null;

    private static TimeSpan? Span(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? TimeSpan.Parse(v.GetString()!, CultureInfo.InvariantCulture) : null;

    private void Save(PriceRefreshState state, DateTimeOffset due, bool rows)
    {
        try
        {
            Directory.CreateDirectory(settings.Directory);
            if (rows)
                Replace(RowsFile, catalog.RefreshedJson());
            Replace(StateFile, StateJson(state, due));
        }
        catch (Exception e)
        {
            log($"price-refresh: the prices are in force but could not be saved ({e.GetType().Name}): a restart will fetch again");
        }
    }

    private static string StateJson(PriceRefreshState s, DateTimeOffset due)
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
            if (s.LastFetchAt is { } f)
                w.WriteString("last_fetch_at", f.ToString("O", CultureInfo.InvariantCulture));
            w.WriteNumber("failures", s.Failures);
            if (s.BodyBytes is { } b)
                w.WriteNumber("body_bytes", b);
            w.WriteString("next_due", due.ToString("O", CultureInfo.InvariantCulture));
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>Text that comes from outside (a model id, a message): no control, format or line-separator character reaches the log, so no line can be forged.</summary>
    private static string Clean(string text) => string.Concat(text.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) is not (UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)));

    private static void Replace(string path, string text)
    {
        var tmp = path + ".new";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }
}
