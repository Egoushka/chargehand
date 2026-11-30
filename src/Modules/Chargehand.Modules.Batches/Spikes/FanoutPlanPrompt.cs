using System.Globalization;
using System.Text;

namespace Chargehand.Modules.Batches.Spikes;

/// <summary>Spike prototype for the dynamic fan-out design's planner prompt (docs/specs/2026-10-18-dynamic-fan-out-design.md, "Interface", lines 77-91, and the "Spike" section's step 1, lines
/// 158-161). Shaped after <see cref="Chargehand.Modules.Batches.Api.ModelPlanner.PlanPrompt"/> (ADR 0049's "Planning") but kept out of that shipped prompt: it asks for parts with <c>paths</c> and a
/// <c>join</c> note, which the real planner does not ask for yet (design line 174, "after a pass"). Not referenced by <see cref="Chargehand.Modules.Batches.Api.BatchPlanner"/> or any shipped code
/// path. Builds the prompt text only; the step 1 spike runs it read-only and reads the answer by eye (design line 158), so no parser is prototyped here.</summary>
internal static class FanoutPlanPrompt
{
    private const int GoalInPrompt = 3000;

    /// <param name="goal">The task's whole goal, for context.</param>
    /// <param name="maxParts">The task's <c>max_parts</c> (2 to 8); the model is told this, not a budget (the design follows the source article: the model is not shown dollars or tokens).</param>
    public static string Build(string id, string goal, int maxParts)
    {
        var text = new StringBuilder();
        text.Append("Answer this question about the repository at the pinned commit. It is one question with one answer: do not split it, do not ask for anything, and do not change any file.\n\n");
        text.Append(CultureInfo.InvariantCulture, $"One task below was sized L and allowed to fan out into parallel parts, run by separate coding sessions at once, each in its own copy of the repository. Propose {FanoutApplier.MinParts} to {maxParts} parts:\n\n");
        text.Append("1. Each part is a complete goal one session can finish on its own, independent of the other parts' sessions (they share no filesystem and do not talk to each other).\n");
        text.Append("2. Each part names the files or directories it expects to change, as at most 20 globs, in `paths`. Two parts whose `paths` overlap are not run in parallel, so prefer more, narrower parts over fewer, wide ones; fewer parts is better when you cannot avoid an overlap.\n");
        text.Append("3. Each part gets a size (S, M or L), the same meaning as elsewhere: S a few files and under about 100 changed lines, M one module or feature, L several modules.\n");
        text.Append("4. Write one `join` note: what a final session, run after every part finished and merged onto one branch, must check and reconcile before it is done. The join redoes none of the parts' work.\n\n");
        text.Append("Read the repository with your tools to decide the split and the paths; do not guess what exists. Name what you looked at in `checked`, one short line each. If the task does not split well into independent parts, answer with no `parts` and say why in `note`.\n\n");
        text.Append("Put the plan in `summary` as exactly one JSON object and nothing else, shaped like this:\n\n");
        text.Append("""{"checked": ["what you read"], "parts": [{"goal": "first part, complete and independent", "size": "M", "paths": ["src/Modules/Foo/**"]}, {"goal": "second part", "size": "M", "paths": ["src/Modules/Bar/**"]}], "join": "run the full test suite and reconcile any shared config the parts both touched", "note": "anything else the caller should know"}""");
        text.Append(CultureInfo.InvariantCulture, $"\n\nThe task:\n\n- id: {id}\n  goal: ");
        var cut = goal.Length > GoalInPrompt ? goal[..GoalInPrompt].TrimEnd() + " [cut]" : goal;
        text.Append(cut.ReplaceLineEndings("\n").Replace("\n", "\n    ", StringComparison.Ordinal)).Append('\n');
        return text.ToString();
    }
}
