using System.Text.RegularExpressions;

namespace Chargehand.Modules.Landing.Api;

/// <summary>One acceptance command of a landing, named so a result can point at it. It is data, never run through a shell by this module.</summary>
public sealed record LandingCheck(string Id, string Command)
{
    /// <summary>The argv the command runs under, set by the service and never by a submission.</summary>
    internal IReadOnlyList<string> Under { get; init; } = [];

    /// <summary>One of the repository's required checks: a verdict a caller recorded is not reused for it.</summary>
    internal bool Required { get; init; }
}

/// <summary>What the landing is for: a spec file at a commit, or an issue number. One of them is required.</summary>
public sealed record LandingSpec(string? Path = null, string? Commit = null, int? Issue = null);

/// <summary>The <c>landing/v1</c> request (ADR 0102, schemas/landing/v1). Typed fields only: there is no shell string in it.</summary>
public sealed record LandingRequest(
    string Repo,
    string Worktree,
    string Base,
    LandingSpec Spec,
    IReadOnlyList<LandingCheck> Checks,
    IReadOnlyList<string> Scope,
    string Risk,
    string Run)
{
    private static readonly Regex Slug = new("^[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9._-]+$", RegexOptions.Compiled);

    public static readonly IReadOnlyList<string> Risks = ["none", "low", "high"];

    /// <summary>The reasons this request cannot be accepted; empty when it can.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (!Slug.IsMatch(Repo ?? ""))
            problems.Add("repo must be owner/name");
        if (string.IsNullOrWhiteSpace(Worktree))
            problems.Add("worktree is required");
        if (string.IsNullOrWhiteSpace(Base))
            problems.Add("base is required");
        if (Spec is null || (string.IsNullOrWhiteSpace(Spec.Path) && Spec.Issue is null))
            problems.Add("spec needs a path or an issue number");
        if (Checks is null || Checks.Any(c => string.IsNullOrWhiteSpace(c.Id) || string.IsNullOrWhiteSpace(c.Command)))
            problems.Add("every check needs an id and a command");
        if (!Risks.Contains(Risk ?? ""))
            problems.Add("risk must be none, low or high");
        if (string.IsNullOrWhiteSpace(Run))
            problems.Add("run is required");
        return problems;
    }
}
