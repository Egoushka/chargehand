using Chargehand.Contracts;

namespace Chargehand.Modules.Accounts.Api;

/// <summary>The request gate for effects only a person may cause (chargehand#1143): money, messages to others, deletes without a backup and force-pushes to a default branch.
/// A request that declares one in <c>origin.effects</c> is refused before any run exists, for every caller; no preset or prompt can lift it.</summary>
public static class EffectGate
{
    public const string Code = "effect_not_allowed";

    public static AccountRefusal? Refusal(RunRequest request)
    {
        var declared = (request.Origin?.Effects ?? []).Where(e => RequestEffects.HumanOnly.Contains(e, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
        return declared.Count == 0
            ? null
            : new(Code, $"the request declares {string.Join(", ", declared)}: only a person may cause that (human-only effects: {string.Join(", ", RequestEffects.HumanOnly)})", AccountRefusal.Forbidden);
    }
}
