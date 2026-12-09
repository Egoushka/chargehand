using System.Text;
using System.Text.RegularExpressions;
using Chargehand.Kernel;

namespace Chargehand.Modules.Pool.Api;

/// <summary>What a producer sends to put one item into the pool (<c>schemas/enqueue/v1</c>).</summary>
/// <param name="Repository"><c>owner/name</c>.</param>
/// <param name="Area">The scope label the producer chooses; 1–64 characters.</param>
/// <param name="Title">1–200 characters.</param>
/// <param name="Body">Up to <see cref="MaxBodyBytes"/> of UTF-8.</param>
/// <param name="Priority">0 normal, higher first; 0–100.</param>
/// <param name="PullRequest">The open pull request this is work on, when it is one.</param>
/// <param name="Issue">The issue this fixes, when it is one; set by the sweep, not by the <c>enqueue</c> tool.</param>
/// <param name="Size"><c>S</c>, <c>M</c> or <c>L</c>, or null.</param>
/// <param name="Source">Who enqueues: <c>enqueue</c> for the tool.</param>
/// <param name="Kind"><c>research</c> or <c>read</c> for a finished item whose answer is reused by repository, commit and normalised question (issue 1194); null for
/// a build or fix item, which this reuse does not cover.</param>
/// <param name="Commit">The repository commit the item's answer is scoped to; required with <paramref name="Kind"/>, a 7 to 40 character hex sha.</param>
public sealed record EnqueueRequest(
    string? Repository,
    string? Area,
    string? Title,
    string? Body,
    int Priority = 0,
    int? PullRequest = null,
    string Source = "enqueue",
    int? Issue = null,
    string? Size = null,
    string? Kind = null,
    string? Commit = null)
{
    /// <summary>A body larger than this is refused with <c>413 too_large</c>.</summary>
    public const int MaxBodyBytes = 16 * 1024;

    /// <summary>The refusal, or null when the request can be written. Messages name the field, never its value.</summary>
    public PoolRefusal? Validate()
    {
        if (string.IsNullOrWhiteSpace(Repository) || Repository.Length > 100 || !PoolPatterns.Repository().IsMatch(Repository))
            return Invalid("repository must be owner/name");
        if (string.IsNullOrWhiteSpace(Area) || Area.Length > 64 || Area.Trim() != Area)
            return Invalid("area must be 1 to 64 characters without surrounding spaces");
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 200)
            return Invalid("title must be 1 to 200 characters");
        if (Body is null)
            return Invalid("body is required");
        if (Priority is < 0 or > 100)
            return Invalid("priority must be 0 to 100");
        if (PullRequest is < 1)
            return Invalid("pull_request must be a positive number");
        if (IssueAndSize() is { } refusal)
            return refusal;
        if (KindAndCommit() is { } kindRefusal)
            return kindRefusal;
        if (Encoding.UTF8.GetByteCount(Body) > MaxBodyBytes)
            return new PoolRefusal(413, "too_large", $"body must be at most {MaxBodyBytes} bytes of UTF-8");
        if (DiffScan.ScanText(Title + "\n" + Body, []) is { Count: > 0 } kinds)
            return new PoolRefusal(422, "secret", $"title or body holds a credential-shaped value ({string.Join(", ", kinds)}); remove it");
        return null;
    }

    private PoolRefusal? IssueAndSize() =>
        Issue is < 1 ? Invalid("issue must be a positive number")
        : Size is not (null or "S" or "M" or "L") ? Invalid("size must be S, M or L")
        : null;

    private PoolRefusal? KindAndCommit() =>
        Kind is not (null or "research" or "read") ? Invalid("kind must be research or read")
        : Kind is not null && (Commit is null || !PoolPatterns.Commit().IsMatch(Commit)) ? Invalid("commit must be a 7 to 40 character hex sha when kind is given")
        : Kind is null && Commit is not null ? Invalid("commit needs kind")
        : null;

    private static PoolRefusal Invalid(string message) => new(400, "invalid", message);
}

internal static partial class PoolPatterns
{
    [GeneratedRegex(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")]
    public static partial Regex Repository();

    [GeneratedRegex(@"^[0-9a-f]{7,40}$")]
    public static partial Regex Commit();
}
