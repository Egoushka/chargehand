using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Chargehand.Modules.Ledger.Api;

/// <summary>A price a refresh added or changed; <paramref name="Old"/> is null for a model the catalog did not know.</summary>
public sealed record PriceChange(string Id, ModelPrice? Old, ModelPrice New);

/// <summary>
/// The one model price table (ADR 0110): the seed <c>prices/models.json</c> embedded in this assembly, overlaid with the rows a refresh
/// read from a live datasheet (<see cref="Refresh"/>), served at <c>GET /v1/prices</c>.
/// A model is found by its row <c>id</c> (or the last segment of a <c>provider/id</c>), else by the first seed row whose <c>match</c> regex
/// is found in the model id; no row means unknown cost. Implements the dictionary the rest of the orchestrator already passes around,
/// so no consumer holds a price of its own. The state swaps as one immutable snapshot, so a reader never sees half a refresh.
/// </summary>
[SuppressMessage("Naming", "CA1710", Justification = "It stands in for the model-to-price dictionary every consumer already takes (ADR 0110)")]
public sealed class PriceCatalog : IReadOnlyDictionary<string, ModelPrice>
{
    private sealed record Row(string Id, ModelPrice Price, string[] Patterns, Regex[] Match, string SourceUrl, string AsOf);

    private sealed record Snapshot(string Json, IReadOnlyList<Row> Rows, Dictionary<string, Row> ById, DateTimeOffset? RefreshedAt, IReadOnlyList<SourcedPrice> Refreshed);

    private readonly IReadOnlyList<Row> _seed;
    private readonly string _about;
    private readonly string? _engines;
    private readonly string _seedAsOf;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _unknown = new(StringComparer.OrdinalIgnoreCase);
    private volatile Snapshot _now;

    /// <summary>Raised once per model id that was looked up and has no price, so a missing row shows up where it is read (it is unknown cost, never free).</summary>
    public event Action<string>? Unknown;

    private PriceCatalog(IReadOnlyList<Row> seed, string about, string? engines)
    {
        _seed = seed;
        _about = about;
        _engines = engines;
        _seedAsOf = seed.Count == 0 ? "" : seed.Max(r => r.AsOf)!;
        _now = Build(seed, null, []);
    }

    /// <summary>The catalog this process serves: the embedded seed, overlaid by any refresh applied to it.</summary>
    public static PriceCatalog Shipped { get; } = LoadShipped();

    /// <summary>The catalog text as served: the seed rows, the refreshed rows, <c>refreshed_at</c> (null until a refresh) and <c>seed_as_of</c>.</summary>
    public string Json => _now.Json;

    /// <summary>When the last refresh was applied; null while only the seed is in force.</summary>
    public DateTimeOffset? RefreshedAt => _now.RefreshedAt;

    /// <summary>The rows the last refresh supplied, to persist so a restart keeps them.</summary>
    public IReadOnlyList<SourcedPrice> Refreshed => _now.Refreshed;

    private static PriceCatalog LoadShipped()
    {
        using var stream = typeof(PriceCatalog).Assembly.GetManifestResourceStream("prices.models.json")
            ?? throw new InvalidOperationException("prices.models.json is not embedded in Chargehand.Modules.Ledger");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Reads a catalog; a row without <c>source_url</c> and <c>as_of</c>, or an invalid regex, throws: a price with no source is unknown, not a row.</summary>
    public static PriceCatalog Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Schema(root);
        var rows = root.GetProperty("models").EnumerateArray().Select(ReadRow).ToList();
        return new PriceCatalog(rows, Text(root, "about") ?? "", root.TryGetProperty("engines", out var engines) ? engines.GetRawText() : null);
    }

    /// <summary>Reads the <c>models</c> of a prices/v1 document (the file a refresh persisted) as sourced prices.</summary>
    public static IReadOnlyList<SourcedPrice> ReadSourced(string json, out DateTimeOffset? refreshedAt)
    {
        using var doc = JsonDocument.Parse(json);
        Schema(doc.RootElement);
        refreshedAt = Text(doc.RootElement, "refreshed_at") is { } at ? DateTimeOffset.Parse(at, CultureInfo.InvariantCulture) : null;
        return doc.RootElement.GetProperty("models").EnumerateArray().Select(ReadRow).Select(r => new SourcedPrice(r.Id, r.Price, r.SourceUrl, r.AsOf)).Where(r => PriceDatasheet.Plausible(r.Price)).ToList();
    }

    /// <summary>
    /// Overlays <paramref name="fresh"/> on the seed (replacing the previous refresh as a whole) and returns what is new or priced differently.
    /// A refreshed row keeps its seed row's <c>match</c> patterns and, when the datasheet gives no long-prompt tier but agrees with the seed on the
    /// base input and output price, the seed's tier. A row in the seed that the datasheet lacks stays: the seed is the offline start, never a deletion.
    /// </summary>
    public IReadOnlyList<PriceChange> Refresh(IReadOnlyList<SourcedPrice> offered, DateTimeOffset now)
    {
        var fresh = offered.GroupBy(f => f.Id, StringComparer.OrdinalIgnoreCase).Select(g => Carry(g.First(), SeedFor(g.Key))).ToList();
        var before = _now;
        var changes = new List<PriceChange>();
        foreach (var f in fresh)
            if (Find(before, f.Id) is var old && (old is null || old != f.Price))
                changes.Add(new PriceChange(f.Id, old, f.Price));
        _now = Build(_seed, now, fresh);
        return changes;
    }

    /// <summary>
    /// True for a row a refresh (or a restore) must not take: one that makes a rate free which has a price today (a zero is not a price, so the previous one
    /// stays), a long-prompt rate that is free beside a priced base rate, or a new model with a free input or output (free is stated by an operator, never assumed).
    /// </summary>
    public bool WouldZero(SourcedPrice row)
    {
        var p = row.Price;
        if (TierFree(p))
            return true;
        if (Find(_now, row.Id) is not { } old)
            return p.Input == 0 || p.Output == 0;
        return Falls(p.Input, old.Input) || Falls(p.Output, old.Output) || Falls(p.CacheRead, old.CacheRead) || Falls(p.CacheWrite, old.CacheWrite)
            || Falls(p.CacheWrite1h, old.CacheWrite1h)
            || (p.LongPrompt is { } t && old.LongPrompt is { } o && (Falls(t.Input, o.Input) || Falls(t.Output, o.Output) || Falls(t.CacheRead, o.CacheRead)
                || Falls(t.CacheWrite, o.CacheWrite) || Falls(t.CacheWrite1h, o.CacheWrite1h)));
    }

    private static bool Falls(decimal? now, decimal? was) => now is 0 && was > 0;

    private static bool TierFree(ModelPrice p) =>
        p.LongPrompt is { } t && ((t.Input == 0 && p.Input > 0) || (t.Output == 0 && p.Output > 0) || (t.CacheRead == 0 && p.CacheRead > 0)
            || (t.CacheWrite == 0 && p.CacheWrite > 0) || (t.CacheWrite1h is 0 && p.CacheWrite1h > 0));

    /// <summary>The seed row a model is priced by today: its own id, else the first row whose <c>match</c> finds it.</summary>
    private Row? SeedFor(string id) =>
        _seed.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)) ?? _seed.FirstOrDefault(r => r.Match.Any(m => m.IsMatch(id)));

    private static SourcedPrice Carry(SourcedPrice f, Row? seed) =>
        f.Price.LongPrompt is null && seed?.Price is { LongPrompt: not null } s && s.Input == f.Price.Input && s.Output == f.Price.Output
            ? f with { Price = f.Price with { LongPrompt = s.LongPrompt } }
            : f;

    private Snapshot Build(IReadOnlyList<Row> seed, DateTimeOffset? at, IReadOnlyList<SourcedPrice> fresh)
    {
        var byFresh = fresh.ToDictionary(f => f.Id, StringComparer.OrdinalIgnoreCase);
        var rows = new List<Row>();
        foreach (var s in seed)
            rows.Add(byFresh.TryGetValue(s.Id, out var f) ? ToRow(f, s.Patterns, s.Match) : s);
        var seedIds = seed.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        rows.AddRange(fresh.Where(f => !seedIds.Contains(f.Id)).Select(f => ToRow(f, [], [])));
        var byId = rows.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);
        return new Snapshot(Serve(rows, at), rows, byId, at, fresh);
    }

    private static Row ToRow(SourcedPrice f, string[] patterns, Regex[] match) => new(f.Id, f.Price, patterns, match, f.SourceUrl, f.AsOf);

    private string Serve(IReadOnlyList<Row> rows, DateTimeOffset? at)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("schema", "prices/v1");
            w.WriteString("unit", "usd_per_million_tokens");
            w.WriteString("about", _about);
            if (at is { } t)
                w.WriteString("refreshed_at", t.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            else
                w.WriteNull("refreshed_at");
            w.WriteString("seed_as_of", _seedAsOf);
            w.WriteStartArray("models");
            foreach (var r in rows)
                WriteRow(w, r, served: true);
            w.WriteEndArray();
            if (_engines is not null)
            {
                w.WritePropertyName("engines");
                w.WriteRawValue(_engines);
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>The refreshed rows alone, as a prices/v1 document with <c>refreshed_at</c>: what a process persists to keep them over a restart.</summary>
    public string RefreshedJson()
    {
        var snap = _now;
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("schema", "prices/v1");
            w.WriteString("unit", "usd_per_million_tokens");
            if (snap.RefreshedAt is { } t)
                w.WriteString("refreshed_at", t.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            w.WriteStartArray("models");
            foreach (var f in snap.Refreshed)
                WriteRow(w, ToRow(f, [], []), served: false);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>A served row carries every contract field (ADR 0110 amendment 2026-12-14): a datasheet-only row matches its own id and a vendor with no 1-hour cache price bills it as the 5-minute write. The persisted refresh file stays as the datasheet gave it.</summary>
    private static void WriteRow(Utf8JsonWriter w, Row r, bool served)
    {
        w.WriteStartObject();
        w.WriteString("id", r.Id);
        if (r.Patterns.Length > 0 || served)
        {
            w.WriteStartArray("match");
            foreach (var p in r.Patterns.Length > 0 ? r.Patterns : [$"^{Regex.Escape(r.Id)}$"])
                w.WriteStringValue(p);
            w.WriteEndArray();
        }
        Rates(w, r.Price.Input, r.Price.Output, r.Price.CacheRead, r.Price.CacheWrite, r.Price.CacheWrite1h, served);
        if (r.Price.LongPrompt is { } l)
        {
            w.WriteStartObject("long_prompt");
            w.WriteNumber("over_tokens", l.OverTokens);
            Rates(w, l.Input, l.Output, l.CacheRead, l.CacheWrite, l.CacheWrite1h, served);
            w.WriteEndObject();
        }
        w.WriteString("source_url", r.SourceUrl);
        w.WriteString("as_of", r.AsOf);
        w.WriteEndObject();
    }

    private static void Rates(Utf8JsonWriter w, decimal input, decimal output, decimal read, decimal write, decimal? write1h, bool served)
    {
        w.WriteNumber("input", input);
        w.WriteNumber("output", output);
        w.WriteNumber("cache_write", write);
        var hour = write1h ?? (served ? write : null);
        if (hour is { } h)
            w.WriteNumber("cache_write_1h", h);
        w.WriteNumber("cache_read", read);
    }

    private static void Schema(JsonElement root)
    {
        if (root.GetProperty("schema").GetString() != "prices/v1")
            throw new InvalidDataException("price catalog: schema must be prices/v1");
    }

    private static Row ReadRow(JsonElement m)
    {
        var id = m.GetProperty("id").GetString() ?? throw new InvalidDataException("price catalog: a row has no id");
        var url = Text(m, "source_url") ?? throw new InvalidDataException($"price catalog: {id} has no source_url");
        var asOf = Text(m, "as_of") ?? throw new InvalidDataException($"price catalog: {id} has no as_of");
        var patterns = m.TryGetProperty("match", out var mm) ? mm.EnumerateArray().Select(e => e.GetString()!).ToArray() : [];
        var match = patterns.Select(p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))).ToArray();
        var price = new ModelPrice(Rate(m, "input"), Rate(m, "output"), Rate(m, "cache_read"), Rate(m, "cache_write"), Opt(m, "cache_write_1h"),
            m.TryGetProperty("long_prompt", out var l)
                ? new LongPromptPrice(l.GetProperty("over_tokens").GetInt64(), Rate(l, "input"), Rate(l, "output"), Rate(l, "cache_read"), Rate(l, "cache_write"), Opt(l, "cache_write_1h"))
                : null);
        return new Row(id, price, patterns, match, url, asOf);
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static decimal Rate(JsonElement e, string name) => e.GetProperty(name).GetDecimal();

    private static decimal? Opt(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetDecimal() : null;

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out ModelPrice value)
    {
        value = Find(_now, key);
        if (value is not null)
            return true;
        if (_unknown.TryAdd(key, true))
            RaiseUnknown(key);
        return false;
    }

    private void RaiseUnknown(string key)
    {
        try
        {
            Unknown?.Invoke(key);
        }
        catch (Exception)
        {
            // A subscriber that fails must not make a price lookup fail.
        }
    }

    private static ModelPrice? Find(Snapshot snap, string key)
    {
        if (snap.ById.TryGetValue(key, out var exact) || (key.LastIndexOf('/') is var slash and >= 0 && snap.ById.TryGetValue(key[(slash + 1)..], out exact)))
            return exact.Price;
        return snap.Rows.FirstOrDefault(row => row.Match.Any(r => r.IsMatch(key)))?.Price;
    }

    public ModelPrice this[string key] => TryGetValue(key, out var v) ? v : throw new KeyNotFoundException(key);
    public bool ContainsKey(string key) => TryGetValue(key, out _);
    public IEnumerable<string> Keys => _now.ById.Keys;
    public IEnumerable<ModelPrice> Values => _now.ById.Values.Select(r => r.Price);
    public int Count => _now.ById.Count;
    public IEnumerator<KeyValuePair<string, ModelPrice>> GetEnumerator() => _now.ById.Select(kv => KeyValuePair.Create(kv.Key, kv.Value.Price)).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
