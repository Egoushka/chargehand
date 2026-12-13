using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Chargehand.Modules.Ledger.Api;

/// <summary>One price with where it came from; the unit of a refresh (ADR 0110, amendment).</summary>
public sealed record SourcedPrice(string Id, ModelPrice Price, string SourceUrl, string AsOf);

/// <summary>
/// Reads a LiteLLM-format datasheet (the one Bifrost publishes) into <see cref="SourcedPrice"/> rows. Pure: no network, no clock.
/// Only a vendor's own model id counts (a key with a provider or region prefix is a reseller or regional price), a row needs its own
/// <c>source</c> URL and both token costs (otherwise the model stays unknown), and only text-token modes are read.
/// </summary>
public static partial class PriceDatasheet
{
    private const decimal PerMillion = 1_000_000m;

    // A cost is later multiplied by a token count (at most long.MaxValue) and a handful of rates, so a rate above this could overflow a decimal.
    private const decimal MostPerToken = decimal.MaxValue / (4m * long.MaxValue) / PerMillion;

    [GeneratedRegex(@"^input_cost_per_token_above_(\d+)k_tokens$")]
    private static partial Regex Tier();

    private static readonly string[] TokenModes = ["chat", "responses", "completion"];

    /// <summary>The rows of <paramref name="json"/>, with <paramref name="asOf"/> (the fetch date, yyyy-MM-dd) as each row's date.</summary>
    public static IReadOnlyList<SourcedPrice> Parse(string json, string asOf)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("price datasheet: the top level is not an object");
        var rows = new List<SourcedPrice>();
        foreach (var entry in doc.RootElement.EnumerateObject())
            if (NameOf(entry) is { } name && IsVendorId(name) && entry.Value.ValueKind == JsonValueKind.Object && SafeRow(name, entry.Value, asOf) is { } row)
                rows.Add(row);
        return rows;
    }

    /// <summary>A key that is not valid text (a lone surrogate) names no model: its row is skipped, not the whole read.</summary>
    private static string? NameOf(JsonProperty entry)
    {
        try
        {
            return entry.Name;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>True when every rate is a price a token can have: not negative, and small enough that a cost cannot overflow (used for rows read back from disk too).</summary>
    public static bool Plausible(ModelPrice p)
    {
        static bool Ok(decimal? d) => d is null || (d >= 0 && d <= MostPerToken * PerMillion);
        return Ok(p.Input) && Ok(p.Output) && Ok(p.CacheRead) && Ok(p.CacheWrite) && Ok(p.CacheWrite1h)
            && (p.LongPrompt is not { } t || (t.OverTokens > 0 && Ok(t.Input) && Ok(t.Output) && Ok(t.CacheRead) && Ok(t.CacheWrite) && Ok(t.CacheWrite1h)));
    }

    /// <summary>A row with a value no price can have (out of range, the wrong type) is not a price: it is skipped, never a failure of the whole read.</summary>
    private static SourcedPrice? SafeRow(string id, JsonElement e, string asOf)
    {
        try
        {
            return Row(id, e, asOf);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>A bare model id: no <c>/</c>, no <c>:</c> or <c>@</c> (a cloud's version suffix), and no dotted vendor or region prefix before the first dash.</summary>
    internal static bool IsVendorId(string key)
    {
        if (key.Length == 0 || key.AsSpan().IndexOfAny("/:@") >= 0 || key.Any(char.IsControl))
            return false;
        var dash = key.IndexOf('-');
        var dot = key.IndexOf('.');
        return dot < 0 || (dash >= 0 && dash < dot);
    }

    private static SourcedPrice? Row(string id, JsonElement e, string asOf)
    {
        if (e.TryGetProperty("mode", out var mode) && (mode.ValueKind != JsonValueKind.String || !TokenModes.Contains(mode.GetString())))
            return null;
        if (Text(e, "source") is not { } source || PerToken(e, "input_cost_per_token") is not { } input || PerToken(e, "output_cost_per_token") is not { } output)
            return null;
        // No cache price in the datasheet means those tokens are billed as ordinary input.
        var read = PerToken(e, "cache_read_input_token_cost") ?? input;
        var write = PerToken(e, "cache_creation_input_token_cost") ?? input;
        var write1h = PerToken(e, "cache_creation_input_token_cost_above_1hr");
        return new SourcedPrice(id, new ModelPrice(input, output, read, write, write1h, LongPrompt(e, input, output, read, write, write1h)), source, asOf);
    }

    /// <summary>The first prompt-size tier (smallest <c>_above_Nk_tokens</c>); a tier price the datasheet leaves out stays at the base rate.</summary>
    private static LongPromptPrice? LongPrompt(JsonElement e, decimal input, decimal output, decimal read, decimal write, decimal? write1h)
    {
        var sizes = e.EnumerateObject().Select(p => Tier().Match(p.Name)).Where(m => m.Success)
            .Select(m => long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= long.MaxValue / 1000 ? n : -1).Where(n => n > 0).ToList();
        if (sizes.Count == 0)
            return null;
        var k = sizes.Min();
        var at = $"_above_{k}k_tokens";
        return new LongPromptPrice(k * 1000, PerToken(e, "input_cost_per_token" + at) ?? input, PerToken(e, "output_cost_per_token" + at) ?? output,
            PerToken(e, "cache_read_input_token_cost" + at) ?? read, PerToken(e, "cache_creation_input_token_cost" + at) ?? write,
            PerToken(e, "cache_creation_input_token_cost_above_1hr" + at) ?? write1h);
    }

    private static decimal? PerToken(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) && d >= 0 && d <= MostPerToken ? decimal.Round(d * PerMillion, 9) : null;

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
