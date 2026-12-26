namespace Chargehand.Modules.Gateway.Api;

/// <summary>A set of declarative context policies and the declared capabilities they read (CE-1, CE-3). It selects by data, never by provider name.</summary>
public sealed class ContextPolicySet
{
    private readonly IReadOnlyList<ContextPolicy> _policies;
    private readonly IReadOnlyList<ModelCapabilities> _models;
    private readonly IReadOnlyDictionary<string, ModelCapabilities> _capabilities;

    public ContextPolicySet(IEnumerable<ContextPolicy> policies, IEnumerable<ModelCapabilities> capabilities)
    {
        _policies = [.. policies];
        _models = [.. capabilities];
        _capabilities = _models.ToDictionary(c => c.Model, StringComparer.Ordinal);
    }

    public IReadOnlyList<ContextPolicy> Policies => _policies;

    public IReadOnlyList<ModelCapabilities> Models => _models;

    /// <summary>The set as the data that made it, so it can travel to the egress container and be rebuilt there.</summary>
    public ContextPolicyDocument Document => new(_models, _policies);

    public ModelCapabilities? CapabilitiesFor(string model) => _capabilities.GetValueOrDefault(model);

    public ContextPolicy? Select(string model, string? modelClass, string? pool = null, string? preset = null, string? taskKind = null) =>
        _policies.FirstOrDefault(p => p.Enabled && p.Match.Matches(model, modelClass, pool, preset, taskKind));

    /// <summary>Derives the edit plan for one call, or null when no policy matches, the model takes no edit, the context is below the derived trigger,
    /// or clearing does not pay for the cache rewrite.</summary>
    public ContextEditPlan? Plan(string model, ContextUsage usage, string? pool = null, string? preset = null, string? taskKind = null)
    {
        if (CapabilitiesFor(model) is not { } capabilities || Select(model, capabilities.ModelClass, pool, preset, taskKind) is not { } policy)
            return null;
        return ContextPolicyEngine.Derive(capabilities, policy, usage);
    }

    /// <summary>Rewrites one request body for the model named in it, or returns null when nothing should change.</summary>
    public ContextApplication? Apply(byte[] body, ContextUsage usage, string? pool = null, string? preset = null, string? taskKind = null)
    {
        if (ContextRequestRewriter.ReadModel(body) is not { } model || CapabilitiesFor(model) is not { } capabilities
            || Select(model, capabilities.ModelClass, pool, preset, taskKind) is not { } policy
            || ContextPolicyEngine.Derive(capabilities, policy, usage) is not { } plan)
            return null;
        return ContextPolicyEngine.Apply(plan, body, capabilities);
    }
}

/// <summary>The provider-neutral decision rules: derive trigger and clear_at_least from declared capabilities, then choose native fields or the gateway fallback.</summary>
public static class ContextPolicyEngine
{
    /// <summary>Derives the edit plan for one call. Trigger is the largest context that still leaves room for a full max-output response;
    /// clear_at_least is the smallest clear that saves more over the expected further calls than rewriting the cache costs (CE-1).</summary>
    public static ContextEditPlan? Derive(ModelCapabilities capabilities, ContextPolicy policy, ContextUsage usage)
    {
        if (!policy.Enabled || capabilities.ContextEditing == ContextEditingMode.None)
            return null;
        var native = capabilities.ContextEditing == ContextEditingMode.Native && capabilities.NativeContextEditing is not null;
        var trigger = Math.Max(0, capabilities.WindowTokens - capabilities.MaxOutputTokens);
        if (usage.ContextTokens < trigger)
            return null;
        var clearAtLeast = DeriveClearAtLeast(capabilities, policy, usage);
        if (clearAtLeast <= 0)
            return null;
        return new ContextEditPlan(
            native ? ContextEditingMode.Native : ContextEditingMode.Gateway,
            trigger,
            Math.Max(0, policy.KeepToolUses),
            clearAtLeast,
            policy.ClearToolInputs,
            policy.ExcludeTools ?? [],
            native ? capabilities.NativeContextEditing : null);
    }

    /// <summary>Zero when clearing cannot pay; otherwise the smallest integer token count whose saving beats the cache rewrite.</summary>
    public static long DeriveClearAtLeast(ModelCapabilities capabilities, ContextPolicy policy, ContextUsage usage)
    {
        if (usage.ContextTokens <= 0 || policy.ExpectedCalls <= 0)
            return 0;
        var averagePrice = usage.CacheReadShare * capabilities.CacheReadPerMtok + (1 - usage.CacheReadShare) * capabilities.InputPerMtok;
        if (averagePrice <= 0)
            return 0;
        var rewrite = capabilities.CacheWritePerMtok;
        if (rewrite <= 0)
            return 1;
        var threshold = usage.ContextTokens * rewrite / (policy.ExpectedCalls * averagePrice + rewrite);
        var clearAtLeast = (long)Math.Floor(threshold) + 1;
        if (clearAtLeast > usage.ContextTokens)
            return 0;
        var saved = policy.ExpectedCalls * clearAtLeast * averagePrice;
        var cost = (usage.ContextTokens - clearAtLeast) * rewrite;
        return saved > cost ? clearAtLeast : 0;
    }

    /// <summary>Applies the plan to one request: native fields plus the beta header when the dialect says so, else gateway-side tool-result clearing.</summary>
    public static ContextApplication? Apply(ContextEditPlan plan, byte[] body, ModelCapabilities capabilities)
    {
        if (plan.Mode == ContextEditingMode.Native && plan.Dialect is { } dialect)
        {
            if (ContextRequestRewriter.HasField(body, dialect.RequestField))
                return null; // a client-set context_management is never overridden (CE-2)
            if (ContextRequestRewriter.AddNativeEdit(body, dialect, plan) is not { } rewritten)
                return null;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [dialect.BetaHeaderName] = dialect.BetaHeaderValue };
            return new ContextApplication(ContextEditingMode.Native, rewritten, headers, 0, $"native:{dialect.Strategy}");
        }
        var field = capabilities.NativeContextEditing?.RequestField ?? "context_management";
        if (ContextRequestRewriter.HasField(body, field))
            return null;
        var (fallbackBody, cleared) = ContextRequestRewriter.ClearOldToolResults(body, plan.KeepToolUses, plan.ClearToolInputs, plan.ExcludeTools);
        if (cleared == 0)
            return null;
        return new ContextApplication(ContextEditingMode.Gateway, fallbackBody, new Dictionary<string, string>(), cleared, $"gateway:cleared={cleared}");
    }
}
