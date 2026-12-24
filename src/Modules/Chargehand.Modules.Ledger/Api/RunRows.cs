using System.Text.Json;
using Chargehand.Contracts;
using Chargehand.Kernel;

namespace Chargehand.Modules.Ledger.Api;

/// <summary>The part of a run-summary/v1 row that only the run record holds.</summary>
internal sealed record RunEnd(RunState Status, string? Preset, DateTimeOffset Finished, decimal? Usd, string? Branch, string? PrUrl, ErrorCode? ErrorCode, long Tokens, string? Credential, SubscriptionUsage? Usage)
{
    public static RunEnd Of(RunRecord run) => new(RunStatus.StateOf(run.Result.Status), run.Preset, run.Finished, run.Result.Usage.Usd, ArtifactField(run.Result, "branch", "branch"),
        ArtifactField(run.Result, "pull-request", "url"), run.Result.Error?.Code, run.Result.Usage.Input + run.Result.Usage.Output, run.Credential, run.SubscriptionUsage);

    private static string? ArtifactField(ResultContract result, string kind, string member)
    {
        var content = result.Artifacts.FirstOrDefault(a => a.Kind == kind)?.Content;
        if (content is null)
            return null;
        try
        {
            using var doc = JsonDocument.Parse(content);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(member, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>What a run list needs of a run's start line, without the request text.</summary>
internal sealed record RunStart(RunSummary Row, string? BootId, int Pid)
{
    /// <summary>The row says <see cref="RunState.Lost"/> until <see cref="With"/> knows better: whether the owner still lives is asked at read time.</summary>
    public static RunStart Of(StartRecord start) => new(
        new("run-summary/v1", start.RunId, RunState.Lost, start.Request.Context.Preset, start.Started, start.ParentRunId, Actor: start.Actor, Kind: start.Request.Driven is null ? "single" : "batch",
            Repository: start.Request.Context.Repository?.Path, Commit: start.Request.Context.Repository?.Commit)
        { Name = RunNames.Of(start.RunId), Origin = start.Request.Origin }, start.BootId, start.Pid);

    public RunSummary With(RunEnd? end) => end is null
        ? Row with { Status = ProcessBoot.OwnerAlive(BootId, Pid) ? RunState.Running : RunState.Lost }
        : Row with
        {
            Status = end.Status,
            Preset = end.Preset ?? Row.Preset,
            FinishedAt = end.Finished,
            Usd = end.Usd,
            Branch = end.Branch,
            PrUrl = end.PrUrl,
            ErrorCode = end.ErrorCode,
            Tokens = end.Tokens,
            Credential = end.Credential,
            SubscriptionUsage = end.Usage,
        };
}
