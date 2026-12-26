namespace Chargehand.Modules.Gateway.Api;

/// <summary>How a model takes context editing: server-side native fields, gateway-side rewriting, or not at all.</summary>
public enum ContextEditingMode
{
    None,
    Native,
    Gateway,
}

/// <summary>How a model compacts context (declared for policy selection; emission is a later slice).</summary>
public enum CompactionMode
{
    None,
    NativeOnDemand,
    NativeThreshold,
    Client,
}

/// <summary>How a model caches prompt prefixes (declared for policy selection; emission is a later slice).</summary>
public enum CachingStyle
{
    None,
    ExplicitBreakpoints,
    AutomaticPrefix,
}

/// <summary>The wire dialect one native context-editing API speaks. Every name is data, so the engine never branches on a provider name.</summary>
/// <param name="BetaHeaderName">The request header that carries the beta opt-in.</param>
/// <param name="BetaHeaderValue">The value added to that header when it is not already present.</param>
/// <param name="Strategy">The edit strategy name written into the edit object.</param>
/// <param name="RequestField">The top-level request field that holds the edits.</param>
/// <param name="EditsField">The field inside that object that holds the edit list.</param>
public sealed record NativeContextDialect(
    string BetaHeaderName,
    string BetaHeaderValue,
    string Strategy,
    string RequestField = "context_management",
    string EditsField = "edits");

/// <summary>Declared capabilities of one model, the chargehand side of the capability manifest (spec 4.3). No provider name is part of the decision.</summary>
/// <param name="Model">The request model id (the <c>model</c> field).</param>
/// <param name="ModelClass">The capability class policies may match (for example a family rendered from the manifest).</param>
/// <param name="WindowTokens">The model's context window.</param>
/// <param name="MaxOutputTokens">The most tokens one response may use; the trigger leaves room for it.</param>
/// <param name="ContextEditing">Which editing path the model accepts.</param>
/// <param name="Compaction">The compaction path declared for the model.</param>
/// <param name="Caching">The caching style declared for the model.</param>
/// <param name="NativeContextEditing">The native dialect; required when <paramref name="ContextEditing"/> is <see cref="ContextEditingMode.Native"/>.</param>
/// <param name="InputPerMtok">Dollars per million uncached input tokens.</param>
/// <param name="OutputPerMtok">Dollars per million output tokens.</param>
/// <param name="CacheReadPerMtok">Dollars per million cached tokens read.</param>
/// <param name="CacheWritePerMtok">Dollars per million tokens written to the cache.</param>
public sealed record ModelCapabilities(
    string Model,
    string ModelClass,
    long WindowTokens,
    long MaxOutputTokens,
    ContextEditingMode ContextEditing,
    CompactionMode Compaction,
    CachingStyle Caching,
    NativeContextDialect? NativeContextEditing = null,
    decimal InputPerMtok = 0,
    decimal OutputPerMtok = 0,
    decimal CacheReadPerMtok = 0,
    decimal CacheWritePerMtok = 0);

/// <summary>The token counts of the last call of a run; The context is their sum.</summary>
public sealed record ContextUsage(long InputTokens, long CacheReadTokens, long CacheWriteTokens)
{
    public long ContextTokens => InputTokens + CacheReadTokens + CacheWriteTokens;

    /// <summary>Share of the context that sits in the cache (read or just written); the rest is billed at the input price.</summary>
    public decimal CacheReadShare => ContextTokens == 0 ? 0 : (decimal)(CacheReadTokens + CacheWriteTokens) / ContextTokens;
}

/// <summary>The edit a policy derives for one call: trigger, keep and clear_at_least are computed, never written in policy data (CE-1).</summary>
public sealed record ContextEditPlan(
    ContextEditingMode Mode,
    long TriggerTokens,
    int KeepToolUses,
    long ClearAtLeastTokens,
    bool ClearToolInputs,
    IReadOnlyList<string> ExcludeTools,
    NativeContextDialect? Dialect);

/// <summary>Which calls a policy applies to; null fields match anything. Model patterns may use <c>*</c>.</summary>
public sealed record ContextPolicyMatch(string? Model = null, string? ModelClass = null, string? Pool = null, string? Preset = null, string? TaskKind = null)
{
    public bool Matches(string model, string? modelClass, string? pool = null, string? preset = null, string? taskKind = null) =>
        (Model is null || Glob(Model, model))
        && (ModelClass is null || string.Equals(ModelClass, modelClass, StringComparison.Ordinal))
        && (Pool is null || string.Equals(Pool, pool, StringComparison.Ordinal))
        && (Preset is null || string.Equals(Preset, preset, StringComparison.Ordinal))
        && (TaskKind is null || string.Equals(TaskKind, taskKind, StringComparison.Ordinal));

    private static bool Glob(string pattern, string value)
    {
        if (pattern == "*")
            return true;
        var parts = pattern.Split('*');
        var index = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0)
                continue;
            var found = value.IndexOf(parts[i], index, StringComparison.Ordinal);
            if (found < 0 || (i == 0 && !pattern.StartsWith('*') && found != 0))
                return false;
            index = found + parts[i].Length;
        }
        return pattern.EndsWith('*') || index == value.Length;
    }
}

/// <summary>A declarative context policy (CE-1): match, keep count and fallback knobs. Token thresholds are derived from capabilities at run time.</summary>
/// <param name="Name">The policy name used in the log.</param>
/// <param name="Match">The models, classes, pools, presets or task kinds the policy applies to.</param>
/// <param name="KeepToolUses">How many recent tool uses survive an edit.</param>
/// <param name="ExpectedCalls">How many further calls the policy assumes remain when weighing the cache rewrite.</param>
/// <param name="ClearToolInputs">Whether cleared tool uses also lose their input arguments.</param>
/// <param name="ExcludeTools">Tool names never cleared.</param>
/// <param name="Enabled">False disables the policy without removing it.</param>
public sealed record ContextPolicy(
    string Name,
    ContextPolicyMatch Match,
    int KeepToolUses,
    int ExpectedCalls,
    bool ClearToolInputs = false,
    IReadOnlyList<string>? ExcludeTools = null,
    bool Enabled = true);

/// <summary>What the gateway applied to one request; null is never returned for a request that changed.</summary>
/// <param name="Mode">The editing path that ran.</param>
/// <param name="Body">The request body to forward.</param>
/// <param name="Headers">Headers to merge into the request, preserving the client's own values.</param>
/// <param name="ClearedToolUses">How many tool results the gateway cleared (zero for a native edit, which the upstream clears).</param>
/// <param name="Summary">One log-safe phrase naming what was applied, never request text.</param>
public sealed record ContextApplication(
    ContextEditingMode Mode,
    byte[] Body,
    IReadOnlyDictionary<string, string> Headers,
    int ClearedToolUses,
    string Summary);
