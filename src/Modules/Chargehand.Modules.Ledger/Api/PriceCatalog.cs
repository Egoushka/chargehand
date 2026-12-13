using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Chargehand.Modules.Ledger.Api;

/// <summary>
/// The one model price table (ADR 0110): <c>prices/models.json</c>, embedded in this assembly and served as-is at <c>GET /v1/prices</c>.
/// A model is found by its row <c>id</c>, else by the first row whose <c>match</c> regex is found in the model id; no row means unknown cost.
/// Implements the dictionary the rest of the orchestrator already passes around, so no consumer holds a price of its own.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1710", Justification = "It stands in for the model-to-price dictionary every consumer already takes (ADR 0110)")]
public sealed class PriceCatalog : IReadOnlyDictionary<string, ModelPrice>
{
    private readonly List<Row> _rows;
    private readonly Dictionary<string, ModelPrice> _byId;

    private sealed record Row(string Id, ModelPrice Price, Regex[] Match, string SourceUrl, string AsOf);

    /// <summary>The catalog text exactly as stored, for the HTTP route and for other processes.</summary>
    public string Json { get; }

    private PriceCatalog(string json, List<Row> rows)
    {
        Json = json;
        _rows = rows;
        _byId = rows.ToDictionary(r => r.Id, r => r.Price, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The catalog shipped with this build.</summary>
    public static PriceCatalog Shipped { get; } = LoadShipped();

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
        if (root.GetProperty("schema").GetString() != "prices/v1")
            throw new InvalidDataException("price catalog: schema must be prices/v1");
        var rows = new List<Row>();
        foreach (var m in root.GetProperty("models").EnumerateArray())
        {
            var id = m.GetProperty("id").GetString() ?? throw new InvalidDataException("price catalog: a row has no id");
            var url = Text(m, "source_url") ?? throw new InvalidDataException($"price catalog: {id} has no source_url");
            var asOf = Text(m, "as_of") ?? throw new InvalidDataException($"price catalog: {id} has no as_of");
            var match = m.TryGetProperty("match", out var mm) ? mm.EnumerateArray().Select(e => new Regex(e.GetString()!, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))).ToArray() : [];
            var price = new ModelPrice(Rate(m, "input"), Rate(m, "output"), Rate(m, "cache_read"), Rate(m, "cache_write"), Opt(m, "cache_write_1h"),
                m.TryGetProperty("long_prompt", out var l)
                    ? new LongPromptPrice(l.GetProperty("over_tokens").GetInt64(), Rate(l, "input"), Rate(l, "output"), Rate(l, "cache_read"), Rate(l, "cache_write"), Opt(l, "cache_write_1h"))
                    : null);
            rows.Add(new Row(id, price, match, url, asOf));
        }
        return new PriceCatalog(json, rows);
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static decimal Rate(JsonElement e, string name) => e.GetProperty(name).GetDecimal();

    private static decimal? Opt(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetDecimal() : null;

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out ModelPrice value)
    {
        if (_byId.TryGetValue(key, out value))
            return true;
        foreach (var row in _rows)
            if (row.Match.Any(r => r.IsMatch(key)))
            {
                value = row.Price;
                return true;
            }
        value = null;
        return false;
    }

    public ModelPrice this[string key] => TryGetValue(key, out var v) ? v : throw new KeyNotFoundException(key);
    public bool ContainsKey(string key) => TryGetValue(key, out _);
    public IEnumerable<string> Keys => _byId.Keys;
    public IEnumerable<ModelPrice> Values => _byId.Values;
    public int Count => _byId.Count;
    public IEnumerator<KeyValuePair<string, ModelPrice>> GetEnumerator() => _byId.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
