using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Chargehand.Contracts;

namespace Chargehand.Automation;

/// <summary>The task started from a board item (ADR 0102): the title, the owner's words the item was filed with and the item's id. The first line is the title, which the pull request's title is cut from. The
/// item's checks are the task's acceptance checks. The board is the owner's own, so the text is not fenced as untrusted; the intake key's reach is the guard.</summary>
public static partial class BoardGoal
{
    public const int MaxTitle = 200;
    public const int MaxAsk = 6000;
    public const int MaxChecks = 20;

    public static string Build(BoardItem item)
    {
        var text = new StringBuilder(OneLine(item.Title));
        if (item.Ask.Trim().Length > 0 && !string.Equals(OneLine(item.Ask), OneLine(item.Title), StringComparison.Ordinal))
            text.Append("\n\n").Append(Cut(item.Ask.Trim(), MaxAsk));
        return text.Append(CultureInfo.InvariantCulture, $"\n\nBoard item: {item.Id}").ToString();
    }

    public static IReadOnlyList<AcceptanceCheck> Acceptance(BoardItem item) => [.. item.Checks.Take(MaxChecks).Select(c => new AcceptanceCheck(c.Run))];

    /// <summary>A task id the request schema takes (<c>^[a-z0-9][a-z0-9_-]{0,63}$</c>) from an item id.</summary>
    public static string TaskId(string id)
    {
        var task = "board-" + Unsafe().Replace(id.ToLowerInvariant(), "-");
        return task.Length <= 64 ? task : task[..64];
    }

    public static string OneLine(string text) => Cut(Whitespace().Replace(text, " ").Trim(), MaxTitle);

    public static string Cut(string text, int max) => text.Length <= max ? text : text[..max].TrimEnd() + " [cut]";

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"[^a-z0-9_-]")]
    private static partial Regex Unsafe();
}
