using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Chargehand.Kernel;
using Microsoft.Extensions.Options;

namespace Chargehand.Modules.Accounts.Api;

/// <summary>A caller of the server besides the owner (ADR 0050). It sees and cancels only its own runs. Every cap left out is no cap; a window is a UTC calendar day or month.</summary>
/// <param name="Name">Lowercase letters, digits and hyphens; <c>owner</c> is the implicit account of <c>api_key_secret</c> and cannot be declared.</param>
/// <param name="MaxPctPerDay7d">Deprecated (ADR 0111): points of the subscription's seven-day window the account's runs used in a UTC day (ADR 0100). Advisory only now: a
/// profile that still sets it loads, and every start it would have refused instead starts and raises an advisory event; null: no share tracked.</param>
/// <param name="MaxPctPerDay5h">The same for the five-hour window, summed over the day's windows; null: no share tracked.</param>
/// <param name="MaxUsdPerDay">Dollars the account's runs may cost in a UTC day, by the results' usage (priced runs only; a subscription run counts tokens).</param>
/// <param name="MaxConcurrentRuns">Runs of this account that are unfinished at once (queued or running).</param>
/// <param name="Driven">Whether the account may start a batch (a request with a <c>driven</c> block): a batch pushes branches and opens pull requests with the server's credential.</param>
/// <param name="Repositories">Directories the account's runs may name as <c>context.repository.path</c>, itself or below; null: any the server allows.</param>
/// <param name="AllowedHosts">Hosts the account's runs may reach through <c>context.repository.path</c> (<c>gh:owner/name</c> is github.com; a URL names its own host); a request naming another host is refused with <c>host_not_allowed</c>. A local path names no host and passes. Null or empty: any host the server allows.</param>
/// <param name="Model">The account's own model credential (ADR 0053); its read-only runs and its batches use it instead of the server's.</param>
/// <param name="AllowServerCredential">An account with no <paramref name="Model"/> may spend the server's model credential. Default false: it is refused instead.</param>
/// <param name="PauseOnForecast">Hold the automated starts charged to this account (<c>automation.account</c>) while its month forecast passes <paramref name="MaxUsdPerMonth"/> (ADR 0076). A person's
/// own run is never held by the forecast. Default false.</param>
/// <param name="PublicClone">The account may send <c>context.repository.path</c> as <c>gh:owner/name</c> for a public repository outside <paramref name="Repositories"/>
/// and <c>repository_roots</c>: the profile's <c>peer_clone</c> resolves it to a shallow, size-checked clone, deleted when the run ends. Default false: such a path is refused as any other
/// repository outside the roots.</param>
public sealed record AccountSettings(string Name, decimal? MaxUsdPerDay = null, decimal? MaxUsdPerMonth = null, long? MaxTokensPerDay = null, long? MaxTokensPerMonth = null,
    int? MaxConcurrentRuns = null, bool Driven = false, IReadOnlyList<string>? Repositories = null, AccountModel? Model = null, bool AllowServerCredential = false, bool PauseOnForecast = false,
    bool PublicClone = false, [property: JsonPropertyName("allowed_hosts")] IReadOnlyList<string>? AllowedHosts = null, [property: JsonPropertyName("max_pct_per_day_7d")] decimal? MaxPctPerDay7d = null, [property: JsonPropertyName("max_pct_per_day_5h")] decimal? MaxPctPerDay5h = null)
    : IValidatableObject
{
    public const string Owner = "owner";

    public static bool ValidName(string name) => Regex.IsMatch(name, "^[a-z][a-z0-9-]{0,31}$");

    /// <summary>The problems of the profile's <c>http.accounts</c>: each account's own, named by <c>accounts.&lt;name&gt;</c>, and a name used twice. Empty when the list is valid.</summary>
    public static IReadOnlyList<string> Problems(IReadOnlyList<AccountSettings> accounts) =>
    [
        .. accounts.SelectMany(account => SettingsValidation.Problems(new AccountSettingsValidator().Validate(null, account)).Select(p => $"accounts.{account.Name}: {p}")),
        .. accounts.GroupBy(a => a.Name).Where(g => g.Count() > 1).Select(g => $"accounts: name '{g.Key}' is used more than once"),
    ];

    IEnumerable<ValidationResult> IValidatableObject.Validate(ValidationContext validationContext) => SettingsValidation.Results(Problems());

    /// <summary>The percent shares a profile still sets, each a warning that it is ignored (ADR 0111): a subscription's daily share only advises now, it never blocks a
    /// start, and only the API dollar caps do.</summary>
    public static IEnumerable<string> Deprecations(IEnumerable<AccountSettings> accounts)
    {
        const string why = "is ignored (ADR 0111): a subscription share is advisory, never blocks a start";
        foreach (var account in accounts)
        {
            if (account.MaxPctPerDay7d is not null) yield return $"accounts.{account.Name}.max_pct_per_day_7d {why}";
            if (account.MaxPctPerDay5h is not null) yield return $"accounts.{account.Name}.max_pct_per_day_5h {why}";
        }
    }

    private IEnumerable<string> PctProblems() =>
        (MaxConcurrentRuns is < 1 ? ["max_concurrent_runs must be at least 1"] : (IEnumerable<string>)[])
        .Concat(new[] { ("max_pct_per_day_7d", MaxPctPerDay7d), ("max_pct_per_day_5h", MaxPctPerDay5h) }.Where(p => p.Item2 is <= 0 or > 100).Select(p => $"{p.Item1} must be above 0 and at most 100"));

    private IEnumerable<string> ModelProblems() => (Model?.Problems() ?? []).Select(p => $"model: {p}").Concat(ThirdPartyProblems());

    /// <summary>A third-party model (a cheap pay-per-token vendor) is capped in dollars and sees only the listed repositories, none under a <c>work</c> directory (D-48); admission re-checks the requested path (<see cref="AccountPolicy"/>).</summary>
    private IEnumerable<string> ThirdPartyProblems()
    {
        if (Model is not { ThirdParty: true })
            yield break;
        if (Model.BaseUrl is null) yield return "model: third_party needs base_url: it marks another vendor's endpoint";
        if (MaxUsdPerDay is null) yield return "model: third_party needs max_usd_per_day";
        if (Repositories is null or []) yield return "model: third_party needs repositories";
        foreach (var r in Repositories ?? [])
            if (HasWorkSegment(r))
                yield return $"repositories: '{r}' is under a work directory, which a third-party model never sees";
    }

    /// <summary>Whether <paramref name="path"/>, with <c>..</c> and <c>.</c> resolved, has a directory named <c>work</c>.</summary>
    public static bool HasWorkSegment(string path) =>
        Path.GetFullPath(path.Replace('\\', '/')).Split('/', '\\').Any(seg => seg.Equals("work", StringComparison.OrdinalIgnoreCase));

    private IEnumerable<string> CapProblems()
    {
        if (MaxUsdPerDay is <= 0) yield return "max_usd_per_day must be above 0";
        if (MaxUsdPerMonth is <= 0) yield return "max_usd_per_month must be above 0";
        if (MaxTokensPerDay is <= 0) yield return "max_tokens_per_day must be above 0";
        if (MaxTokensPerMonth is <= 0) yield return "max_tokens_per_month must be above 0";
    }

    public IEnumerable<string> Problems()
    {
        if (!ValidName(Name)) yield return "name must be lowercase letters, digits and hyphens, starting with a letter, at most 32 characters";
        if (Name == Owner) yield return "owner is the account of api_key_secret; pick another name";
        foreach (var problem in CapProblems())
            yield return problem;
        foreach (var problem in PctProblems())
            yield return problem;
        if (PauseOnForecast && MaxUsdPerMonth is null) yield return "pause_on_forecast needs max_usd_per_month: the forecast has no cap to pass";
        foreach (var h in AllowedHosts ?? [])
            if (!Regex.IsMatch(h, "^[a-z0-9]([a-z0-9.-]*[a-z0-9])?$"))
                yield return $"allowed_hosts: '{h}' is not a lowercase host name";
        if (Repositories?.Any(r => !Path.IsPathRooted(r)) == true) yield return "repositories must be absolute paths";
        foreach (var problem in ModelProblems())
            yield return problem;
    }
}

/// <summary>An account's validator, source-generated (ADR 0060).</summary>
[OptionsValidator]
public sealed partial class AccountSettingsValidator : IValidateOptions<AccountSettings>;

/// <summary>An account's own model credential (ADR 0053), named by secret item: an Anthropic API key, or the key a gateway issued with that gateway's <paramref name="BaseUrl"/>.
/// The server resolves it when the account's first run needs it; no key is ever in the profile.</summary>
/// <param name="ApiKeySecret">The secret item holding the API key (or the gateway's key).</param>
/// <param name="BaseUrl">An Anthropic-compatible gateway's base URL; null: Anthropic's own API.</param>
/// <param name="ThirdParty">The endpoint is another vendor's (DeepSeek, Moonshot), not Anthropic or a gateway to it. The account then needs <c>max_usd_per_day</c> and <c>repositories</c>, none under a <c>work</c> directory. Default false.</param>
/// <param name="OauthTokenSecret">Never allowed: a subscription token is the owner's plan, and the profile refuses it here with that reason instead of ignoring it.</param>
public sealed record AccountModel(string? ApiKeySecret = null, string? BaseUrl = null, string? OauthTokenSecret = null, bool ThirdParty = false)
{
    public IEnumerable<string> Problems()
    {
        if (OauthTokenSecret is not null) yield return "oauth_token_secret is not allowed for an account: a subscription token is the owner's plan, cannot be priced or capped in dollars, and lending it out spends the owner's limits; use api_key_secret";
        if (string.IsNullOrWhiteSpace(ApiKeySecret)) yield return "api_key_secret is required";
        if (BaseUrl is null)
            yield break;
        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
            yield return "base_url must be an absolute http or https URL";
        else if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            yield return "base_url must be the gateway's base path only, with no credentials, query or fragment";
    }
}
