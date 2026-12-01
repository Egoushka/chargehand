using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Handover.Api;

namespace Chargehand.Modules.Intake.Api;

/// <summary>ADR 0051: work that starts without a caller. Unset, nothing is watched. The Intake module owns these settings (ADR 0060); <c>Chargehand.Automation</c> reads them until it is ported.</summary>
/// <param name="Github">Issues and comments on GitHub that start a driven batch; null: not watched.</param>
/// <param name="Schedules">Work that runs on a clock within a monthly cap (ADR 0068); null: none.</param>
/// <param name="Account">An account of <c>http.accounts</c> that every automated start (GitHub, schedules) is charged to and admitted as (ADR 0076): its caps, budget clamps, concurrency
/// limit and opt-in forecast pause apply. Null: they run as the owner, with no account caps.</param>
/// <param name="Sweep">The issue sweep (automation.sweep); null: off.</param>
/// <param name="Board">Approved items of the owner's work board that start a driven batch (ADR 0102); null: not watched.</param>
/// <param name="Notify">Where a driven task's question or partial stop is sent with its answer options (ADR 0077); null: nowhere, it waits in the inbox.</param>
public sealed record AutomationSettings(AutomationGitHub? Github = null, AutomationSchedules? Schedules = null, string? Account = null, AutomationNotify? Notify = null, SweepSettings? Sweep = null, AutomationBoard? Board = null)
{
    /// <param name="drivenEnabled">Whether <c>driven.enabled</c> is set.</param>
    public void Validate(bool drivenEnabled, DrivenIntegrator? integrator)
    {
        Github?.Validate(drivenEnabled, integrator);
        Schedules?.Validate(drivenEnabled);
        Notify?.Validate(drivenEnabled);
        Sweep?.Validate(Github is not null);
        Board?.Validate(drivenEnabled);
    }

    /// <summary>The keys the profile sets that are accepted and ignored, one line each, for the server to write once at startup.</summary>
    public IEnumerable<string> Deprecations()
    {
        const string why = "deprecated and ignored since 0.19.4: spend is bounded by automation.account's dollar caps (ADR 0076), slots by max_concurrent";
        if (Github?.MaxStartsPerDay is not null) yield return $"automation.github.max_starts_per_day is {why}";
        if (Github?.MaxReviewsPerDay is not null) yield return $"automation.github.max_reviews_per_day is {why}";
    }
}

/// <summary>A label on an issue, or a mention of the bot in a comment, by an allowed author starts a driven batch of one task (ADR 0051). chargehand polls: the server is not reachable from GitHub.
/// It reads and comments as the GitHub App of <c>driven.integrator</c>, which needs the Issues permission (read and write) besides the ones ADR 0046 lists.</summary>
/// <param name="Repositories">The repositories watched, <c>owner/repo</c> to the server's checkout of it (under <c>repository_roots</c>). Opt-in: a repository not listed is never read, unless
/// <paramref name="Discover"/> is on.</param>
/// <param name="AllowedAuthors">Logins whose label or comment starts a batch. Required; an empty list means nothing triggers, and a comment or label from anyone else is ignored.</param>
/// <param name="Label">The label that triggers (default <c>chargehand</c>); the person who applied it must be an allowed author.</param>
/// <param name="Mention">The mention that triggers in a comment (default <c>@chargehand</c>).</param>
/// <param name="PollSeconds">How often the repositories are read (default 120).</param>
/// <param name="BudgetClass">The size class of a triggered task when the issue has no <c>size:S</c>, <c>size:M</c> or <c>size:L</c> label (default M); it sets the governor's budget (ADR 0045).</param>
/// <param name="MaxTokensTotal">The token cap of a triggered batch (default 2,000,000); binds on a subscription and on an API key.</param>
/// <param name="MaxUsdTotal">The dollar cap of a triggered batch (default 5); binds where the credential is priced.</param>
/// <param name="MaxConcurrent">Triggered batches running at once (default 2); a trigger over it waits for a slot.</param>
/// <param name="MaxStartsPerDay">Deprecated, ignored since 0.19.4 (ADR 0081): spend is bounded by <c>automation.account</c>'s dollar caps. Accepted so a profile that sets it still loads.</param>
/// <param name="MaxReviewRounds">Review rounds per pull request (default 3, 0 to turn the loop off): comments of allowed authors on a chargehand pull request start a session on its branch. The CI fixer's attempts count
/// against the same cap of 3 per pull request, so rounds and fix attempts together never pass it (ADR 0051).</param>
/// <param name="ReviewPulls">Review every open, non-draft pull request of the watched repositories once per head commit and comment the findings (default false).</param>
/// <param name="MaxReviewsPerDay">Deprecated, ignored since 0.19.4 (ADR 0081), like <paramref name="MaxStartsPerDay"/>: reviews are admitted as <c>automation.account</c> too.</param>
/// <param name="MaxReviewBacklog">Pull requests chargehand opened that wait for a review, per repository, at which new driven starts wait (default 3, 0 turns the check off; ADR 0084). A merge, a close or a review frees a place.</param>
/// <param name="SubscriptionBlock">A new driven start while a running task's rate-limit pause has not reset: false (default) warns in the server log and goes on, true waits with reason <c>subscription</c> (ADR 0084).</param>
/// <param name="MaxStartsPerHour">Driven starts in the last hour at which new starts wait (reason <c>breaker</c>; default 30, 0 turns it off): a brake on a loop, not a budget (ADR 0084).</param>
/// <param name="BreakerCooldownMinutes">How long a repository whose last 3 batches failed holds new starts, counted from the last failure (default 120; ADR 0084). A later success ends the streak.</param>
/// <param name="Discover">Also watch every repository the App's installations can see, each cloned into <c>&lt;worker_root&gt;/repos/&lt;owner&gt;/&lt;repo&gt;</c> and fetched with the App's token (default false).
/// A repository in <paramref name="Repositories"/> keeps its own checkout.</param>
/// <param name="PriorityLabels">Label names that set a waiting trigger's place in the queue, highest first (default <c>priority:high</c>, <c>priority:low</c>; issue #576). An issue with exactly one of
/// these labels waits ahead of one with a label later in the list, or none; one with more than one of them is not ranked by it, the same as having none. Checked before source, size and age.</param>
/// <param name="Subgate">Subgate's admission before a start on the subscription: a hold queues the start (reason <c>subscription share</c>); null: off (default), and unreachable means the start goes on.</param>
/// <param name="Harvest">The quota harvester (issue #792): issues with its label wait for the end of a subscription window that still has quota left; null: off, and they start like any other.</param>
/// <param name="ReviewComments">Post a comment for every finished review (default true). Off is quiet mode: a clean review is recorded in the intake state, clears the head for a merge and posts nothing; only a blocking finding posts its one comment.</param>
/// <param name="ReviewBlockConfidence">A review finding at or above this confidence blocks a merge and starts a review round (default 0.8); a review with none is the approval.</param>
/// <param name="AppLogin">The integrator App's login (<c>&lt;slug&gt;[bot]</c>), whose pull requests <paramref name="ReviewPulls"/> also reviews; left out, it is read from the integrator's <c>app_slug</c>.</param>
public sealed partial record AutomationGitHub(IReadOnlyDictionary<string, AutomationRepository>? Repositories = null, IReadOnlyList<string>? AllowedAuthors = null, string Label = "chargehand",
    string Mention = "@chargehand", int PollSeconds = 120, string BudgetClass = "M", long MaxTokensTotal = 2_000_000, decimal MaxUsdTotal = 5m, int MaxConcurrent = 2, int? MaxStartsPerDay = null, int MaxReviewRounds = 3,
    bool ReviewPulls = false, int? MaxReviewsPerDay = null, bool Discover = false, int MaxReviewBacklog = 3, bool SubscriptionBlock = false, int MaxStartsPerHour = 30, int BreakerCooldownMinutes = 120,
    IReadOnlyList<string>? PriorityLabels = null, AutomationHarvest? Harvest = null, decimal ReviewBlockConfidence = 0.8m, string? AppLogin = null, AutomationSubgate? Subgate = null, bool ReviewComments = true)
{
    /// <summary>Where discovered repositories are cloned, under <c>worker_root</c>.</summary>
    public const string ClonesDirectory = "repos";

    public const int MinPollSeconds = 30;

    public static readonly IReadOnlyList<string> DefaultPriorityLabels = ["priority:high", "priority:low"];

    /// <summary>The priority labels this profile uses, highest first; <see cref="DefaultPriorityLabels"/> when the profile sets none.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> EffectivePriorityLabels => PriorityLabels ?? DefaultPriorityLabels;

    internal void Validate(bool drivenEnabled, DrivenIntegrator? integrator)
    {
        List<string> problems = [.. SourceProblems(drivenEnabled, integrator), .. TriggerProblems(), .. HarvestProblems(), .. LimitProblems()];
        if (problems.Count > 0)
            throw new ChargehandException(ErrorCode.InvalidRequest, $"automation.github: {string.Join("; ", problems)}", "Fix automation.github in the profile; docs/guide/intake.md lists the keys.");
    }

    private IEnumerable<string> SourceProblems(bool drivenEnabled, DrivenIntegrator? integrator)
    {
        if (!drivenEnabled || integrator is not { AppId: not null, PrivateKeySecret: not null })
            yield return "needs driven.enabled and the GitHub App of driven.integrator (app_id, private_key_secret), which reads and comments";
        if (Repositories is not { Count: > 0 } && !Discover)
            yield return "repositories must list at least one owner/repo, or discover must be true";
        foreach (var (name, repository) in Repositories ?? new Dictionary<string, AutomationRepository>())
        {
            if (!RepositoryName().IsMatch(name)) yield return $"repositories key '{name}' must be owner/repo";
            if (string.IsNullOrWhiteSpace(repository?.Path)) yield return $"repositories.{name}.path must be the server's checkout of the repository";
        }
        if (AllowedAuthors is null)
            yield return "allowed_authors is required (an empty list means nothing triggers)";
        foreach (var login in AllowedAuthors ?? [])
            if (!Login().IsMatch(login)) yield return $"allowed_authors entry '{login}' must be a GitHub login";
    }

    private IEnumerable<string> TriggerProblems()
    {
        if (!LabelName().IsMatch(Label)) yield return "label must be a label name without commas";
        if (!MentionName().IsMatch(Mention)) yield return "mention must be @ and a GitHub login";
        if (PollSeconds is < MinPollSeconds or > 3600) yield return $"poll_seconds must be {MinPollSeconds} to 3600";
        if (PriorityLabels is { Count: 0 }) yield return "priority_labels must not be empty; leave it out for the default";
        foreach (var label in PriorityLabels ?? [])
            if (!LabelName().IsMatch(label)) yield return $"priority_labels entry '{label}' must be a label name without commas";
        if (PriorityLabels is { } priority && priority.Distinct(StringComparer.Ordinal).Count() != priority.Count)
            yield return "priority_labels must not repeat a name";
    }

    private IEnumerable<string> HarvestProblems()
    {
        if (Harvest is not { } harvest)
            yield break;
        if (!LabelName().IsMatch(harvest.Label)) yield return "harvest.label must be a label name without commas";
        if (harvest.Label.Equals(Label, StringComparison.OrdinalIgnoreCase)) yield return "harvest.label must not be the trigger label";
        if (harvest.LeadMinutes is < 1 or > 300) yield return "harvest.lead_minutes must be 1 to 300";
        if (harvest.MaxPerDay is < 1 or > 100) yield return "harvest.max_per_day must be 1 to 100";
        if (harvest.WindowHours is < 1 or > 168) yield return "harvest.window_hours must be 1 to 168";
    }

    private IEnumerable<string> LimitProblems()
    {
        if (BudgetClass is not ("S" or "M" or "L")) yield return "budget_class must be S, M or L";
        if (MaxTokensTotal < 1) yield return "max_tokens_total must be above 0";
        if (MaxUsdTotal <= 0) yield return "max_usd_total must be above 0";
        if (MaxConcurrent is < 1 or > 10) yield return "max_concurrent must be 1 to 10";
        if (MaxStartsPerHour is < 0 or > 1000) yield return "max_starts_per_hour must be 0 to 1000";
        if (BreakerCooldownMinutes is < 1 or > 10080) yield return "breaker_cooldown_minutes must be 1 to 10080";
        if (MaxReviewBacklog is < 0 or > 50) yield return "max_review_backlog must be 0 to 50";
        if (ReviewBlockConfidence is < 0 or > 1) yield return "review_block_confidence must be 0 to 1";
        if (MaxReviewRounds is < 0 or > DrivenCiFix.AttemptCap) yield return $"max_review_rounds must be 0 to {DrivenCiFix.AttemptCap}";
    }

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")]
    private static partial Regex RepositoryName();

    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})(?:\[bot\])?$")]
    private static partial Regex Login();

    [GeneratedRegex(@"^[^,\s][^,]{0,49}$")]
    private static partial Regex LabelName();

    [GeneratedRegex(@"^@[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$")]
    private static partial Regex MentionName();
}

/// <summary>The quota harvester (issue #792): subscription quota that would expire unused at a window's reset runs low-priority work instead. An issue with <paramref name="Label"/> waits (reason
/// <c>harvest</c>) until the window resets within <paramref name="LeadMinutes"/> and has quota left; then the waiting ones start, <c>size:S</c> first, at most <paramref name="MaxPerDay"/> a UTC day.
/// Every start is still admitted as <c>automation.account</c>, so its daily dollar and token caps hold too.</summary>
/// <param name="Label">The label that marks an issue as harvest work (default <c>priority:low</c>).</param>
/// <param name="LeadMinutes">How close to the window's reset harvest work may start (default 30).</param>
/// <param name="MaxPerDay">Harvested starts per UTC day (default 3).</param>
/// <param name="WindowHours">The length of a subscription window, to project the next reset from the last one a running task reported (default 5). Until one is reported, no window is known and harvest
/// work waits.</param>
/// <param name="Url">subgate's base URL.</param>
/// <param name="Consumer">The consumer name subgate knows chargehand as.</param>
/// <param name="TokenSecret">The secret-store item holding the consumer's bearer token.</param>
/// <param name="TimeoutSeconds">How long one call may take before the start goes on without subgate (default 3).</param>
public sealed record AutomationSubgate(string Url, string Consumer, string TokenSecret, int TimeoutSeconds = 3);

public sealed record AutomationHarvest(string Label = "priority:low", int LeadMinutes = 30, int MaxPerDay = 3, int WindowHours = 5);

/// <param name="Path">The checkout the server reads the base commit from and the batch works from (ADR 0023); its <c>origin</c> is the repository.</param>
public sealed record AutomationRepository(string Path);

/// <summary>The issue sweep (see the issue-sweep design). Off unless <paramref name="Enabled"/>.</summary>
/// <param name="At">Clock times of day (<c>HH:mm</c>) in <paramref name="TimeZone"/>; null: the default times.</param>
/// <param name="Days">The days a scheduled sweep runs; null: every day.</param>
/// <param name="MaxSortsPerSweep">The most model calls one sweep makes, across all repositories; cached verdicts cost none.</param>
/// <param name="NightAt">One more clock time (<c>HH:mm</c>) in <paramref name="TimeZone"/>, alongside <paramref name="At"/>'s daytime times, so an automated start is not confined to the
/// hours an operator is likely to have set there while the subscription sits idle overnight (chargehand#532); null: no night slot (default).</param>
public sealed record SweepSettings(bool Enabled = false, IReadOnlyList<string>? At = null, IReadOnlyList<DayOfWeek>? Days = null, string TimeZone = "UTC", int MaxSortsPerSweep = 200,
    string? NightAt = null)
{
    public static readonly IReadOnlyList<string> DefaultAt = ["08:00", "15:00", "20:00"];

    public IReadOnlyList<string> Times => At ?? DefaultAt;

    public IReadOnlyList<DayOfWeek> RunDays => Days ?? Enum.GetValues<DayOfWeek>();

    /// <summary><see cref="Times"/> plus <see cref="NightAt"/> when it is set: every clock time <see cref="SweepSchedule"/> fires at.</summary>
    public IReadOnlyList<string> AllTimes => NightAt is null ? Times : [.. Times, NightAt];

    /// <param name="githubSet">Whether <c>automation.github</c> is set: the sweep reads its repositories.</param>
    internal void Validate(bool githubSet)
    {
        List<string> problems = [];
        if (Enabled && !githubSet)
            problems.Add("needs automation.github, whose repositories it sweeps");
        foreach (var time in Times)
            if (!TimeOnly.TryParseExact(time, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
                problems.Add($"at entry '{time}' must be HH:mm");
        if (Times.Count == 0)
            problems.Add("at must list at least one time");
        if (NightAt is not null && !TimeOnly.TryParseExact(NightAt, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
            problems.Add($"night_at '{NightAt}' must be HH:mm");
        foreach (var day in RunDays)
            if (!Enum.IsDefined(day)) problems.Add($"days entry {(int)day} is not a day of the week");
        if (!KnownZone(TimeZone))
            problems.Add($"time_zone '{TimeZone}' is not a known time zone");
        if (MaxSortsPerSweep is < 1 or > 5000)
            problems.Add("max_sorts_per_sweep must be 1-5000");
        if (problems.Count > 0)
            throw new ChargehandException(ErrorCode.InvalidRequest, $"automation.sweep: {string.Join("; ", problems)}", "Fix automation.sweep in the profile.");
    }

    public static bool KnownZone(string id)
    {
        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return false;
        }
    }
}
