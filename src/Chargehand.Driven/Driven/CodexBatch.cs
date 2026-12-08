using Chargehand.Config;
using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Batches.Api;
using Chargehand.Modules.Forge.Api;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Modules.Sessions.Api;
using Chargehand.Modules.Tasks.Api;

namespace Chargehand.Driven;

/// <summary>ADR 0109: what differs when the batch's sessions run Codex (<c>driven.agent: codex</c>). The Claude Code path is in <see cref="DrivenRun"/> and does not pass through here.</summary>
internal static class CodexBatch
{
    /// <summary>The variable Codex reads an API key from.</summary>
    internal const string ApiKeyVariable = "CODEX_API_KEY";

    /// <summary>The profile runs its driven sessions on Codex.</summary>
    internal static bool Runs(Profile profile) => string.Equals(profile.Driven?.Agent, DrivenAgents.Codex, StringComparison.Ordinal);

    /// <summary>The <c>codex</c> block; a refusal when the profile names the agent without it.</summary>
    internal static CodexSettings Block(Profile profile) => profile.Codex ?? throw new ChargehandException(ErrorCode.InvalidRequest, "driven.agent is codex but the profile has no codex block",
        "Add codex (version, and home or api_key_secret) to the profile, or set driven.agent to claude_code.");

    /// <summary>The model credential a session gets: the API key under <see cref="ApiKeyVariable"/>; none with a subscription home, which is mounted and not an environment variable.</summary>
    internal static Dictionary<string, string> Environment(CodexSettings codex, Func<string, string> secret) =>
        codex.ApiKeySecret is { } item ? new Dictionary<string, string> { [ApiKeyVariable] = secret(item) } : [];

    /// <summary>The hosts Codex reaches, from <see cref="CodexAgent"/>; none for a batch that runs Claude Code.</summary>
    internal static IReadOnlyList<string> Hosts(CodexSettings? codex) => codex is null ? [] : CodexAgent.Instance.EgressHosts(codex.IsSubscription);

    /// <summary>A Codex batch has a dollar price only with an API key; a subscription home has none.</summary>
    internal static bool Priced(CodexSettings codex) => codex.ApiKeySecret is not null;

    /// <summary>A dollar cap holds on counted tokens priced from the profile's table: a priced run whose model has no price would run with its spend unrecorded, so it is refused before anything is created.
    /// A subscription home is not priced and no dollar cap counts it.</summary>
    internal static void CheckPriced(CodexSettings codex, Func<string, ModelPrice?> priceOf)
    {
        var model = codex.Model ?? "";
        if (Priced(codex) && priceOf(model) is null)
            throw new ChargehandException(ErrorCode.RuntimeUncapped, $"codex model '{model}' has no price in the profile, so the run's dollar cap cannot hold on it",
                "Set codex.model and add its price to the profile's prices, or run codex on a subscription home.");
    }

    /// <summary>The distinct subscription homes configured: a login is one session at a time, so each home is one session. Today one block holds one home; a per-runner home would join this list.</summary>
    internal static IReadOnlyList<string> Homes(CodexSettings codex) =>
        [.. new[] { codex.Home }.Where(h => !string.IsNullOrEmpty(h)).Select(h => h!).Distinct(StringComparer.Ordinal)];

    /// <summary>The batch's parallelism with a subscription home: no more sessions than distinct homes. An API key is not capped here.</summary>
    internal static BatchOptions Limit(BatchOptions options, CodexSettings codex) =>
        codex.IsSubscription ? options with { MaxParallel = Math.Min(options.MaxParallel ?? int.MaxValue, Math.Max(1, Homes(codex).Count)) } : options;

    /// <summary>Best-of-N runs one task's attempts side by side, which a subscription home's one session forbids.</summary>
    internal static bool WrapsBestOfN(CodexSettings? codex) => codex is not { IsSubscription: true };
}

public sealed partial class DrivenRun
{
    /// <summary>The setup of a batch whose sessions run Codex: no <c>claude_code</c> block, no account credential, no API fallback, no gateway route and no token exchange.</summary>
    private BatchSetup CodexSetupOf(BatchRunContext c, DrivenServices s, DrivenSettings settings, BatchOptions options, IStartGate gate, ISessionRouter? sessions)
    {
        var codex = CodexBatch.Block(profile);
        var image = ImageOf(settings);
        var (drivenPreset, kind) = PresetOf(c.Request, settings);
        CodexBatch.CheckPriced(codex, profile.PriceOf);
        var priced = CodexBatch.Priced(codex);
        var perTaskUsd = Math.Min(kind.Budget.MaxUsd, c.Request.Driven!.MaxUsdTotal ?? decimal.MaxValue);
        var limits = DrivenBatch.Limits(c.Request, CodexBatch.Limit(options, codex), drivenPreset, perTaskUsd, priced, _tasks, gate);
        var environment = CodexBatch.Environment(codex, name => Resolve(s, name));
        return new BatchSetup(s, settings, null, image, drivenPreset, codex.Model ?? "", null, priced, limits, PushOf(s, settings), environment, SitesOf(s), null, sessions, codex, codex.Version);
    }
}
