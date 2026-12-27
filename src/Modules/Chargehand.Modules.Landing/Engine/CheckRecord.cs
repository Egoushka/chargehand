using System.Globalization;
using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>The ledger's <c>check</c> row, one per check of a checked landing, passed or not: how long it waited before the check began and behind what, how long
/// the check ran, what it ran, and whether it was answered ahead of its turn. A speed change is measured from these rows. A time or a count that nothing
/// states reads <c>unknown</c>. The service itself skips every check of a landing or runs every one of them; the reused count in a row is what the check
/// command reports about the units it did not run again.</summary>
internal static class CheckRecord
{
    private const int TailLimit = 2000;

    /// <summary>A check that ran: at this turn (<paramref name="askedAhead"/> null), or ahead of it, when the turn asked for its result at that moment.</summary>
    public static void Ran(LandingLedger ledger, LandSubmission sub, LandingCheck check, CheckRun run, DateTimeOffset? askedAhead, IReadOnlyList<string> literals)
    {
        var turn = TurnOf(ledger.Rows(), sub);
        var row = Row(turn, check, askedAhead is null ? "run" : "ahead", run.Passed, run.Began, run.Elapsed, run.Output);
        if (askedAhead is { } asked)
            row["ahead_wait_s"] = [Seconds(asked, ledger.Now)];
        else
            row["prepare_s"] = [Seconds(turn.Started, run.Began)];
        row["infra"] = [run.Infra ?? ""];
        if (run.Passed)
        {
            string Redacted(string text) => DiffScan.Redact(text, literals).Text;
            var tail = Redacted(run.Tail);
            row["tail"] = [tail[Math.Max(0, tail.Length - TailLimit)..]];
            row["counts"] = [.. run.Output.Summaries.Select(Redacted)];
            row["skips"] = [.. run.Output.Skips.Select(Redacted)];
            row["build"] = [Redacted(run.Output.Build ?? "")];
        }
        ledger.Append("stage", sub.Id, sub.Repo, row);
    }

    /// <summary>A check whose verdict for this tree was already recorded: nothing ran.</summary>
    public static void Known(LandingLedger ledger, LandSubmission sub, LandingCheck check, bool passed) =>
        ledger.Append("stage", sub.Id, sub.Repo, Row(TurnOf(ledger.Rows(), sub), check, "recorded", passed, ledger.Now, TimeSpan.Zero, CheckOutput.Unknown));

    private static Dictionary<string, string[]> Row(Turn turn, LandingCheck check, string source, bool passed, DateTimeOffset? began, TimeSpan elapsed, CheckOutput output) => new()
    {
        ["what"] = ["check"],
        ["check"] = [check.Id],
        ["source"] = [source],
        ["ahead"] = [source == "ahead" ? "1" : "0"],
        ["passed"] = [passed ? "1" : "0"],
        ["wait_s"] = [Seconds(turn.Submitted, began)],
        ["queue_s"] = [Seconds(turn.Submitted, turn.Started)],
        ["behind"] = [.. turn.Behind],
        ["restarts"] = [turn.Restarts.ToString(CultureInfo.InvariantCulture)],
        ["run_s"] = [elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)],
        ["gate_s"] = [Count(output.GateSeconds)],
        ["files"] = [output.Files],
        ["selected"] = [Count(output.Selected)],
        ["reused"] = [Count(output.Reused)],
        ["run"] = [Count(output.Ran)],
    };

    private static string Count(int? n) => n?.ToString(CultureInfo.InvariantCulture) ?? "unknown";

    private static string Seconds(DateTimeOffset? from, DateTimeOffset? to) =>
        from is { } f && to is { } t ? Math.Max(0, (t - f).TotalSeconds).ToString("0.0", CultureInfo.InvariantCulture) : "unknown";

    /// <summary>This landing's wait, as the ledger has it, so it holds over a restart.</summary>
    /// <param name="Behind">The landings of its lane that had a turn between its submission and its own.</param>
    private sealed record Turn(DateTimeOffset? Submitted, DateTimeOffset? Started, IReadOnlyList<string> Behind, int Restarts);

    private static Turn TurnOf(IReadOnlyList<Dictionary<string, string[]>> rows, LandSubmission sub)
    {
        var turn = new Turn(null, null, [], 0);
        var behind = new List<string>();
        string? holder = null;
        // A forced landing runs beside the others, so neither lane waits behind the other. Read from the submission rows: the checks of
        // <paramref name="sub"/> already hold the repository's required ones, which is not what says its lane.
        var forced = rows.Where(r => Field(r, "kind") == "submission").GroupBy(r => Field(r, "id"), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => LandingRows.Submission(g.Last()).Forced, StringComparer.Ordinal);
        var mine = forced.GetValueOrDefault(sub.Id);
        foreach (var row in rows.Where(r => string.Equals(Field(r, "repo"), sub.Repo, StringComparison.OrdinalIgnoreCase)
            && forced.GetValueOrDefault(Field(r, "id")) == mine))
        {
            var (kind, id, what) = (Field(row, "kind"), Field(row, "id"), Field(row, "what"));
            if (id != sub.Id)
            {
                if (what == "started")
                {
                    holder = id;
                    if (turn is { Submitted: not null, Started: null } && !behind.Contains(id))
                        behind.Add(id);
                }
                else if (kind == "verdict" && holder == id)
                    holder = null;
            }
            else if (kind == "verdict")
            {
                turn = new Turn(null, null, [], 0);
                behind.Clear();
            }
            else if (kind == "submission" && turn.Submitted is null)
            {
                turn = turn with { Submitted = At(row) };
                if (holder is not null)
                    behind.Add(holder);     // it had the turn when this one arrived
            }
            else if (what == "started")
                turn = turn with { Started = At(row) };
            else if (what == "recovered")
                turn = turn with { Restarts = turn.Restarts + 1 };
        }
        return turn with { Behind = behind };
    }

    private static string Field(Dictionary<string, string[]> row, string key) => row.TryGetValue(key, out var v) && v.Length > 0 ? v[0] : "";

    private static DateTimeOffset? At(Dictionary<string, string[]> row) =>
        DateTimeOffset.TryParse(Field(row, "at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
}
