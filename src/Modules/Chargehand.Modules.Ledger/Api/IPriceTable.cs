using Chargehand.Kernel;

namespace Chargehand.Modules.Ledger.Api;

/// <summary>Prices token counts with the orchestrator's own table, cache-write surcharge included (ADR 0011).</summary>
public interface IPriceTable
{
    /// <summary>Null: no price entry for <paramref name="model"/> (ADR 0026) — unknown cost, not free.</summary>
    decimal? PriceUsd(string model, TokenCounts tokens);
}

/// <summary>USD per million tokens. <paramref name="CacheWrite"/> is the 5-minute write; <paramref name="CacheWrite1h"/> and
/// <paramref name="LongPrompt"/> (the rates above a prompt size) come from the catalog and are null for a plain price.</summary>
public sealed record ModelPrice(decimal Input, decimal Output, decimal CacheRead, decimal CacheWrite, decimal? CacheWrite1h = null, LongPromptPrice? LongPrompt = null)
{
    /// <summary>The rates that apply to a prompt of <paramref name="promptTokens"/> (input, cache reads and writes).</summary>
    public ModelPrice For(long promptTokens) =>
        LongPrompt is { } l && promptTokens > l.OverTokens ? new ModelPrice(l.Input, l.Output, l.CacheRead, l.CacheWrite, l.CacheWrite1h) : this;
}

/// <summary>The rates a model charges when the prompt is longer than <paramref name="OverTokens"/>.</summary>
public sealed record LongPromptPrice(long OverTokens, decimal Input, decimal Output, decimal CacheRead, decimal CacheWrite, decimal? CacheWrite1h = null);

/// <summary>
/// OpenCode reports output without reasoning (gateway completion = output + reasoning), and input without
/// cache reads and writes; each class is billed at its own rate.
/// </summary>
public sealed class PriceTable(IReadOnlyDictionary<string, ModelPrice> prices) : IPriceTable
{
    /// <summary>Totals over any number of requests, at the base rates: the size of each request's prompt, which picks a long-prompt tier, is not in a total.
    /// A caller that has the requests prices each with <see cref="PriceRequestUsd"/>.</summary>
    public decimal? PriceUsd(string model, TokenCounts tokens) =>
        prices.TryGetValue(model, out var p) ? Usd(p, tokens) : null;

    /// <summary>One request: the long-prompt tier applies when its prompt (input, cache reads and writes) is over the tier's size.</summary>
    public decimal? PriceRequestUsd(string model, TokenCounts tokens) =>
        prices.TryGetValue(model, out var p) ? Usd(p.For(tokens.Input + tokens.CacheRead + tokens.CacheWrite), tokens) : null;

    private static decimal Usd(ModelPrice p, TokenCounts tokens) =>
        (tokens.Input * p.Input + (tokens.Output + tokens.Reasoning) * p.Output + tokens.CacheRead * p.CacheRead + tokens.CacheWrite * p.CacheWrite) / 1_000_000m;
}
