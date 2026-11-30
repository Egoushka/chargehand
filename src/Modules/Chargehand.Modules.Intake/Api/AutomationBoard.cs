using Chargehand.Contracts;
using Chargehand.Kernel;

namespace Chargehand.Modules.Intake.Api;

/// <summary>Approved items of the owner's work board start a driven batch of one task (ADR 0102). chargehand polls the board's daemon with the board's intake key, which may add, list, claim, post and move
/// an item to review, and only for items that have a work kind. An item is picked when it is a task in <c>inbox</c> or <c>planned</c>, carries at least one check and names a path under one of
/// <paramref name="Roots"/>; its checks become the task's acceptance checks.</summary>
/// <param name="Url">The board daemon's base URL (<c>http://127.0.0.1:4317</c>).</param>
/// <param name="KeyFile">The file that holds the board's intake key, read at each call. The path is in the profile, the key never is.</param>
/// <param name="WorkspaceRoot">The directory whose <c>&lt;root&gt;/&lt;name&gt;</c> folders are the checkouts an item's first path points into (<c>personal/wheelhouse/**</c> is <c>&lt;WorkspaceRoot&gt;/personal/wheelhouse</c>).</param>
/// <param name="Roots">The first path segments that may be worked on (default <c>personal</c>). An item with a path outside them is never claimed.</param>
/// <param name="PollSeconds">How often the board is read (default 120).</param>
/// <param name="BudgetClass">The size class of a task (default M); it sets the governor's budget (ADR 0045).</param>
/// <param name="MaxTokensTotal">The token cap of a batch (default 2,000,000).</param>
/// <param name="MaxUsdTotal">The dollar cap of a batch (default 5).</param>
/// <param name="MaxConcurrent">Board batches running at once (default 2); a ready item waits for a slot, unclaimed.</param>
/// <param name="MaxStartsPerHour">Board starts in the last hour at which new starts wait (default 30, 0 turns it off): a brake on a loop, not a budget.</param>
/// <param name="MaxLoadPerCpu">The one-minute load average per CPU above which no new item is claimed (default 0.7, 0 turns it off): the host is shared with CI.</param>
public sealed record AutomationBoard(string? Url = null, string? KeyFile = null, string? WorkspaceRoot = null, IReadOnlyList<string>? Roots = null, int PollSeconds = 120, string BudgetClass = "M",
    long MaxTokensTotal = 2_000_000, decimal MaxUsdTotal = 5m, int MaxConcurrent = 2, int MaxStartsPerHour = 30, double MaxLoadPerCpu = 0.7, IReadOnlyDictionary<string, string>? Repositories = null)
{
    public IReadOnlyList<string> AllowedRoots => Roots is { Count: > 0 } ? Roots : ["personal"];

    internal void Validate(bool drivenEnabled)
    {
        List<string> problems = [.. Problems(drivenEnabled)];
        if (problems.Count > 0)
            throw new ChargehandException(ErrorCode.InvalidRequest, $"automation.board: {string.Join("; ", problems)}", "Fix automation.board in the profile; docs/guide/intake.md lists the keys.");
    }

    private IEnumerable<string> Problems(bool drivenEnabled)
    {
        if (!drivenEnabled)
            yield return "needs driven.enabled";
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            yield return "url must be an absolute http or https URL";
        if (string.IsNullOrWhiteSpace(KeyFile))
            yield return "key_file must be the path of the board's intake key";
        if (string.IsNullOrWhiteSpace(WorkspaceRoot) || !Path.IsPathRooted(WorkspaceRoot))
            yield return "workspace_root must be an absolute path";
        foreach (var root in AllowedRoots)
            if (string.IsNullOrWhiteSpace(root) || root.Contains('/') || root is "." or ".." || string.Equals(root, "work", StringComparison.OrdinalIgnoreCase))
                yield return $"roots entry '{root}' must be one folder name, and never work";
        foreach (var problem in LimitProblems())
            yield return problem;
    }

    private IEnumerable<string> LimitProblems()
    {
        foreach (var (name, path) in Repositories ?? new Dictionary<string, string>())
            if (string.IsNullOrWhiteSpace(name) || name.Contains('/') || !Path.IsPathRooted(path))
                yield return $"repositories entry '{name}' must map one repository name to an absolute path";
        if (PollSeconds is < AutomationGitHub.MinPollSeconds or > 3600) yield return $"poll_seconds must be {AutomationGitHub.MinPollSeconds} to 3600";
        if (BudgetClass is not ("S" or "M" or "L")) yield return "budget_class must be S, M or L";
        if (MaxTokensTotal < 1) yield return "max_tokens_total must be above 0";
        if (MaxUsdTotal <= 0) yield return "max_usd_total must be above 0";
        if (MaxConcurrent is < 1 or > 10) yield return "max_concurrent must be 1 to 10";
        if (MaxStartsPerHour is < 0 or > 1000) yield return "max_starts_per_hour must be 0 to 1000";
        if (MaxLoadPerCpu is < 0 or > 16) yield return "max_load_per_cpu must be 0 to 16";
    }
}
