namespace Chargehand.Modules.Journal.Api;

/// <summary>One recorded action of a driven run (ADR 0090, first slice), written as an <c>events/v1</c> envelope.</summary>
/// <param name="Id">Unique per <paramref name="Source"/>: the tool call's id, or a deterministic id for a handover step.</param>
/// <param name="Source"><c>chargehand/session</c> or <c>chargehand/handover</c>.</param>
/// <param name="Type"><c>&lt;domain&gt;.&lt;noun&gt;.&lt;past verb&gt;</c>, e.g. <c>chargehand.tool.called</c>.</param>
/// <param name="Subject">The tool's name or the handover step.</param>
/// <param name="Summary">One line that says what was done; never a file's content or a command's output.</param>
/// <param name="Effect"><c>read</c>, <c>write</c>, <c>external</c> or <c>irreversible</c>.</param>
/// <param name="InputSha256">The SHA-256 of the tool call's full input; null for a handover step.</param>
public sealed record ActionEvent(string Id, string Source, string Type, string Subject, DateTimeOffset Time, string Run, string Summary, string Effect, string? InputSha256 = null);
