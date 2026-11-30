namespace Chargehand.Modules.Accounts.Api;

/// <summary>Why a paid call may run (ADR 0104). A free model is tried first for every class that has one; the paid slot needs one of these.</summary>
public static class PaidReasons
{
    public const string GradeNo = "grade-no";
    public const string AllExhausted = "all-exhausted";
    public const string FreeFailed = "free-failed";
    public const string QualityClass = "quality-class";
    public const string NoFreeTask = "no-free-task";
    public const string WorkFence = "work-fence";
    public const string MixedBrief = "mixed-brief";

    public static readonly IReadOnlyList<string> All = [GradeNo, AllExhausted, FreeFailed, QualityClass, NoFreeTask, WorkFence, MixedBrief];

    /// <summary>A listed reason, or the caller's own as <c>stated:&lt;why&gt;</c>.</summary>
    public static bool IsValid(string? reason) =>
        reason is not null && (All.Contains(reason) || (reason.StartsWith("stated:", StringComparison.Ordinal) && reason["stated:".Length..].Trim().Length > 0));
}
