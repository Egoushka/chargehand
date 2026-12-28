using System.Text.Json.Serialization;

namespace Chargehand.Contracts;

/// <summary>run-status/v1: a run that has not finished (HTTP 202 and 410 bodies), and the data of each progress event.</summary>
public sealed record RunStatus(
    string ContractVersion,
    string RunId,
    RunState Status,
    RunEventKind? Event = null,
    DateTimeOffset? At = null,
    string? Action = null,
    string? ExecutedAction = null,
    int? Nodes = null,
    string? NodeId = null,
    ResultStatus? NodeStatus = null,
    decimal? Usd = null,
    string? Detail = null,
    ResultContract? Result = null,
    string? TaskId = null,
    string? Branch = null,
    string? PrUrl = null,
    decimal? UsdTotal = null,
    int? Turns = null,
    long? Tokens = null,
    SessionStage? Stage = null,
    decimal? UsdEstimate = null,
    long? CacheRead = null,
    long? CacheWrite = null,
    bool? UsdEstimatePartial = null,
    string? Actor = null,
    int? MemoryPeakMb = null,
    string? Runner = null)
{
    /// <summary>The run's friendly name, like "Brave Capybara"; the id stays the key.</summary>
    public string? Name { get; init; }

    /// <summary>Driven sessions, container_started: the model the session runs on, as the profile or the router names it.</summary>
    public string? Model { get; init; }

    public static RunStatus Of(string runId, RunState status, RunEventKind? kind = null) => new("run-status/v1", runId, status, kind, DateTimeOffset.UtcNow) { Name = RunNames.Of(runId) };

    /// <summary>The run state a finished run's result status maps to.</summary>
    public static RunState StateOf(ResultStatus status) => Enum.Parse<RunState>(status.ToString());
}

/// <summary>Lost: the process that ran it ended before it finished. The last four mirror result/v1's status.</summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<RunState>))]
public enum RunState { Queued, Running, Lost, Completed, NeedsInput, Failed, Denied }

[JsonConverter(typeof(SnakeCaseEnumConverter<RunEventKind>))]
public enum RunEventKind { Accepted, Started, Intake, NodeStarted, NodeFinished, RunFinished, ContainerStarted, SessionProgress, VerifyFinished, Pushed, PrOpened, TaskFinished, Governor, Integrated, Question, Plan, Operator, VerifyStarted }

/// <summary>The <c>change</c> skill's step a driven session is on, by its latest tool call: research, write, test, review (the order <c>chargehand runs adherence</c> checks).</summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<SessionStage>))]
public enum SessionStage { Research, Write, Test, Review }
