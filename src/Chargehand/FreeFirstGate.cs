using Chargehand.Config;
using Chargehand.Contracts;
using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Research.Api;

namespace Chargehand;

/// <summary>Free models first (spec 2026-11-25, ADR 0103): the one place a run is offered the free models of its task class, and the one that says when a free attempt gives way to the next.
/// The repository is identified by the server's own mapping, never by the caller's text (<see cref="RepositoryIdentity"/>); the list is read from its mounted file on every run.</summary>
/// <param name="freeRuntime">The OpenCode runtime the free models run on; the profile's <c>opencode</c> block.</param>
public sealed class FreeFirstGate(Profile profile, FreeFirstSettings settings, IRepositoryVisibility visibility, IWorkerRuntime freeRuntime, Action<string>? warn = null)
{
    private readonly FreeCooldown _cooling = new(settings.Cooldown);

    public IWorkerRuntime Runtime => freeRuntime;

    /// <summary>One line per model call (ADR 0104); a no-op without <c>free_first.ledger_file</c>.</summary>
    public CallLedger Ledger { get; } = new(settings.LedgerFile);

    /// <summary>The line that asks for the smallest useful answer, for a run of <paramref name="task"/>; empty without a class.</summary>
    public string Brief(FreeTask? task) => task is { } t ? FreeBrief.Text(settings, t) : "";

    /// <summary>Remembers a free model that hit its limit, so the next run skips it for a while.</summary>
    public void Cool(string model) => _cooling.Cool(model);

    /// <summary>The free models to try for a run of <paramref name="preset"/> on <paramref name="repositoryPath"/>, minus <paramref name="tried"/>; or the reason there are none.</summary>
    public async Task<FreeOffer> OfferAsync(string preset, NodeKind kind, string? repositoryPath, string? commit, IReadOnlySet<string> tried, CancellationToken ct)
    {
        var task = FreeTaskClass.For(preset, kind.Model, kind.Writes);
        if (task is null || kind.Writes)
            return FreeOffer.None(task is null ? "the node has no task class" : "edit runs are not routed to free models", task);
        if (settings.Quality.Contains(preset, StringComparer.OrdinalIgnoreCase))
            return FreeOffer.None($"preset {preset} is a quality class", task, paidReason: PaidReasons.QualityClass);
        var (catalog, problem) = FreeModelCatalog.Load(settings.ModelsFile!);
        if (problem is not null)
        {
            warn?.Invoke(problem);
            return FreeOffer.None(problem, task, paidReason: PaidReasons.GradeNo);
        }
        var (forge, path) = await RepositoryIdentity.IdentifyAsync(profile, repositoryPath, ct).ConfigureAwait(false);
        return await FreeRoute.OfferAsync(catalog, settings, visibility, path ?? repositoryPath, forge, task, tried, ct, commit, _cooling.Cooling()).ConfigureAwait(false);
    }

    /// <summary>Writes the call's ledger row and cools a model that hit its limit. A ledger that refuses a row (no consumer id) fails the run's recording loudly rather than dropping the call.</summary>
    public void Record(string runId, FreeOffer? offer, bool free, string model, bool afterFreeFailure, ResultContract result)
    {
        if (free && Outcome(result) == "failed:rate_limited")
            Cool(model);
        var reason = free ? (afterFreeFailure ? "fallback" : "first-try") : offer?.PaidReason ?? (afterFreeFailure ? PaidReasons.FreeFailed : "stated:no-free-offer");
        var outcome = result.Status switch { ResultStatus.Completed => "used", ResultStatus.Failed => "failed", _ => "pending" };
        Ledger.Append(new CallRow(Guid.NewGuid().ToString("N")[..12], runId, FreeBrief.LedgerClass(offer?.Task), model, free, reason, result.Usage.Input, result.Usage.Output, outcome));
    }

    /// <summary>The note the run record keeps about the offer.</summary>
    public static string Describe(FreeOffer offer) =>
        offer.Models.Count > 0 ? $"offered {offer.Task?.ToString().ToLowerInvariant()}/{offer.Tier?.ToString().ToLowerInvariant()}: {string.Join(", ", offer.Models)}"
            : $"none{(offer.Task is { } t ? $" ({t.ToString().ToLowerInvariant()})" : "")}: {offer.Reason}";

    /// <summary>Whether a free attempt's result hands the run to the next model: a rate limit, an unavailable provider or model, a worker that ended failed, or a result that failed its own checks
    /// all arrive as a failed result with one of these codes and nothing produced. Anything else (a cancel, a cost cap, a bad request or checkout, which every model would meet again) is the run's own end.</summary>
    public static bool FallsThrough(ResultContract result) =>
        result.Status == ResultStatus.Failed && result.Artifacts.Count == 0 && result.Error?.Code is
            ErrorCode.RateLimited or ErrorCode.ProviderUnavailable or ErrorCode.RuntimeUnavailable or ErrorCode.RuntimeVersionMismatch or ErrorCode.InvalidResult
            or ErrorCode.VerificationFailed or ErrorCode.SessionFailed or ErrorCode.SessionStalled or ErrorCode.DeadlineExceeded or ErrorCode.IntakeFailed or ErrorCode.Internal;

    /// <summary>How an attempt ended, for the run record. The free OpenCode models' "Free usage limit reached" is a rate limit here, though the shared check (<c>ChargehandException.RateLimited</c>)
    /// leaves that wording alone for driven sessions, so the run's own error code stays as it was.</summary>
    public static string Outcome(ResultContract result) =>
        result.Status != ResultStatus.Failed ? result.Status.ToString().ToLowerInvariant()
        : result.Error?.Message?.Contains("Free usage limit", StringComparison.OrdinalIgnoreCase) == true ? "failed:rate_limited"
        : $"failed:{Snake(result.Error?.Code)}";

    /// <summary>What went wrong in a failed attempt, scrubbed of keys and cut short; null when it did not fail.</summary>
    public static string? Detail(ResultContract result)
    {
        if (result.Status != ResultStatus.Failed || result.Error?.Message is not { Length: > 0 } message)
            return null;
        var clean = Kernel.ChargehandException.Scrub(message);
        return clean.Length > 200 ? clean[..200] : clean;
    }

    private static string Snake(ErrorCode? code) =>
        code is null ? "unknown" : string.Concat(code.Value.ToString().Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
}
