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
/// <param name="Kind">Null, or <see cref="PoolItem.SessionKind"/> for an item the caller's own session runs: it waits in the line for display and cancel, is never started by the pool, and ends with the done route.</param>
/// <param name="IdempotencyKey">The caller's own key for this task, 1–200 characters; the same key from the same source again writes nothing and answers the first item.</param>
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
    string? IdempotencyKey = null,
    string? Kind = null)
{
    /// <summary>A body larger than this is refused with <c>413 too_large</c>.</summary>
    public const int MaxBodyBytes = 16 * 1024;

    /// <summary>The producer's own reference to the ask this comes from (a message, a board row), 1–200 characters; without one, an issue's item names the issue. Kept on the job (ADR 0113).</summary>
    public string? Ask { get; init; }

    /// <summary>What decides that the ask is met, 1–2000 characters: a command, or a sentence someone can check. It is recorded, never run.</summary>
    public string? Acceptance { get; init; }

    /// <summary>The id of the session to tell when the job ends (ADR 0114). A replay with another one adds it.</summary>
    public string? ReplyTo { get; init; }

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
        if (Encoding.UTF8.GetByteCount(Body) > MaxBodyBytes)
            return new PoolRefusal(413, "too_large", $"body must be at most {MaxBodyBytes} bytes of UTF-8");
        if (DiffScan.ScanText(string.Join('\n', Title, Body, Ask, Acceptance), []) is { Count: > 0 } kinds)
            return new PoolRefusal(422, "secret", $"title, body, ask or acceptance holds a credential-shaped value ({string.Join(", ", kinds)}); remove it");
        return null;
    }

    private PoolRefusal? IssueAndSize() =>
        Issue is < 1 ? Invalid("issue must be a positive number")
        : Size is not (null or "S" or "M" or "L") ? Invalid("size must be S, M or L")
        : Kind is not (null or PoolItem.SessionKind) ? Invalid("kind must be session or absent")
        : IdempotencyKey is { } k && (k.Length is 0 or > 200 || k.Trim() != k) ? Invalid("idempotency_key must be 1 to 200 characters without surrounding spaces")
        : Ask is { } a && (a.Length is 0 or > 200 || a.Trim() != a) ? Invalid("ask must be 1 to 200 characters without surrounding spaces")
        : Acceptance is { } c && (string.IsNullOrWhiteSpace(c) || c.Length > 2000) ? Invalid("acceptance must be 1 to 2000 characters")
        : ReplyTo is { } to && !PoolPatterns.Session().IsMatch(to) ? Invalid("reply_to must be a session id of 1 to 128 letters, digits and ._:-")
        : null;

    private static PoolRefusal Invalid(string message) => new(400, "invalid", message);
}

internal static partial class PoolPatterns
{
    [GeneratedRegex(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")]
    public static partial Regex Repository();

    [GeneratedRegex(@"^[A-Za-z0-9._:-]{1,128}\z")]
    public static partial Regex Session();
}
