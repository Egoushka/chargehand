namespace Chargehand.Automation;

/// <param name="Run">The shell command; it must end with exit code 0.</param>
public sealed record BoardCheck(string Label, string Run);

/// <param name="Work">The item's work kind; the board's intake key sees items that have one and no others.</param>
/// <param name="Paths">The lanes the item names (<c>personal/wheelhouse/**</c>).</param>
/// <param name="Ask">The owner's words the item was filed with; empty when none.</param>
/// <param name="UpdatedAt">The board's own clock (epoch milliseconds); a trigger is an item at one update time.</param>
public sealed record BoardItem(string Id, string Kind, string Title, string? Work, string State, string? Owner, string Ask, IReadOnlyList<string> Paths, IReadOnlyList<BoardCheck> Checks, long UpdatedAt);

/// <summary>The work board as board intake sees it (ADR 0102): the daemon's board operations an intake key may call.</summary>
public interface IBoardHost
{
    /// <exception cref="IntakeException">The board did not answer or refused.</exception>
    Task<IReadOnlyList<BoardItem>> ListAsync(string state, CancellationToken ct);

    Task<BoardItem> ShowAsync(string id, CancellationToken ct);

    /// <summary>Makes the key the item's owner and moves it to <c>active</c>. A conflict (another owner, an overlapping lane) is an <see cref="IntakeException"/> with status 409.</summary>
    Task ClaimAsync(string id, CancellationToken ct);

    Task PostAsync(string id, string text, CancellationToken ct);

    /// <summary>The intake key may move an item to <c>review</c> only.</summary>
    Task ReviewAsync(string id, CancellationToken ct);
}
