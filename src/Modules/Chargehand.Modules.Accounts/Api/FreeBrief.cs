namespace Chargehand.Modules.Accounts.Api;

/// <summary>The smallest useful answer for a task class: a cap on output tokens and a brief that asks for it (ADR 0104). Caps are starting values; <c>free_first.max_output_tokens</c> overrides them per class.</summary>
public static class FreeBrief
{
    private static readonly Dictionary<FreeTask, (int Tokens, string Shape)> Defaults = new()
    {
        [FreeTask.Ask] = (1500, "the answer"),
        [FreeTask.Review] = (2000, "a findings list, one line each"),
        [FreeTask.Plan] = (3000, "the plan"),
        [FreeTask.Mechanical] = (500, "the result only"),
        [FreeTask.Critic] = (800, "a verdict and its reasons"),
        [FreeTask.Edit] = (4000, "the diff"),
    };

    public static int MaxOutputTokens(FreeFirstSettings settings, FreeTask task) =>
        settings.MaxOutputTokens?.FirstOrDefault(c => string.Equals(c.Key, task.ToString(), StringComparison.OrdinalIgnoreCase)).Value is > 0 and var set ? set : Defaults[task].Tokens;

    /// <summary>The line appended to the task text.</summary>
    public static string Text(FreeFirstSettings settings, FreeTask task) =>
        $"\n\nAnswer with the smallest useful output: {Defaults[task].Shape}, at most {MaxOutputTokens(settings, task)} tokens. Do not restate the input.";

    /// <summary>The class name the call ledger shares with the workspace's model classes.</summary>
    public static string LedgerClass(FreeTask? task) => task switch
    {
        FreeTask.Review or FreeTask.Critic => "review",
        FreeTask.Plan => "design",
        FreeTask.Mechanical => "mechanical",
        FreeTask.Ask => "research",
        _ => "build",
    };
}
