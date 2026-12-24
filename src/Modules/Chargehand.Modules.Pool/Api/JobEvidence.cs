using System.Text.RegularExpressions;
using Chargehand.Kernel;

namespace Chargehand.Modules.Pool.Api;

/// <summary>Something recorded about a job that its result card shows (ADR 0113). A single-valued fact is the latest recorded one; open points add up.</summary>
/// <param name="Kind">One of the constants here.</param>
public sealed record JobFact(string Kind, string Value, DateTimeOffset? At = null)
{
    /// <summary>The ask in the asker's own words. Written by the pool from the enqueue only.</summary>
    public const string AskWords = "ask_words";

    /// <summary>The live version that carries the job's change: what a check has to be about to count.</summary>
    public const string Version = "version";

    /// <summary>What the change gives the person who asked.</summary>
    public const string Gives = "gives";

    /// <summary>The link where the result can be seen.</summary>
    public const string See = "see";

    /// <summary>One thing that is still open.</summary>
    public const string OpenPoint = "open";

    /// <summary>Why a caller may not record this fact, or null. Messages name the field, never its value.</summary>
    public PoolRefusal? Validate()
    {
        var problem = Kind switch
        {
            Version => JobText.Line(Value, 200) ? null : "version must be 1 to 200 characters on one line without surrounding spaces",
            Gives => JobText.Words(Value) ? null : "gives must be 1 to 2000 characters",
            See => JobText.Link(Value) ? null : "see must be an http or https URL without credentials, at most 2000 characters",
            OpenPoint => JobText.Words(Value) ? null : "open must be 1 to 2000 characters",
            _ => "kind must be version, gives, see or open",
        };
        return problem is null ? JobText.Secret(Value) : JobText.Invalid(problem);
    }
}

/// <summary>One look at a job's result: what was checked, how, at which live version, and when the pool recorded it. Exactly one way of looking is given: a command and its exit code, a URL and
/// its status, or a picture and whether it passed. The pool records what it is told; it runs and fetches nothing.</summary>
public sealed record JobCheck(string What, string LiveVersion)
{
    public string? Command { get; init; }
    public int? ExitCode { get; init; }
    public string? Url { get; init; }
    public int? Status { get; init; }

    /// <summary>A path to a picture of the result.</summary>
    public string? Picture { get; init; }

    /// <summary>What the picture showed; only with <see cref="Picture"/>, the other ways carry their own result.</summary>
    public bool? Passed { get; init; }

    /// <summary>Set by the pool.</summary>
    public DateTimeOffset At { get; init; }

    /// <summary>Exit code 0, a 2xx status, or a picture that passed.</summary>
    public bool Ok => Command is not null ? ExitCode == 0 : Url is not null ? Status is >= 200 and < 300 : Passed == true;

    /// <summary>The way it was looked at and what came back, for a person.</summary>
    public string How() =>
        Command is not null ? FormattableString.Invariant($"`{Command}` exited {ExitCode}")
        : Url is not null ? FormattableString.Invariant($"{Url} answered HTTP {Status}")
        : $"picture {Picture} {(Passed == true ? "passed" : "failed")}";

    public PoolRefusal? Validate()
    {
        if (!JobText.Line(What, 200))
            return JobText.Invalid("what must be 1 to 200 characters on one line without surrounding spaces");
        if (!JobText.Line(LiveVersion, 200))
            return JobText.Invalid("live_version must be 1 to 200 characters on one line without surrounding spaces");
        if (new[] { Command is not null || ExitCode is not null, Url is not null || Status is not null, Picture is not null || Passed is not null }.Count(way => way) != 1)
            return JobText.Invalid("give one of command and exit_code, url and status, or picture and passed");
        return ValidateWay() is { } problem ? JobText.Invalid(problem) : JobText.Secret(string.Join('\n', What, LiveVersion, Command, Url, Picture));
    }

    private string? ValidateWay()
    {
        if (Command is not null || ExitCode is not null)
            return Command is not null && JobText.Words(Command) && ExitCode is not null ? null : "a command check needs command (1 to 2000 characters) and exit_code";
        if (Url is not null || Status is not null)
            return Url is not null && JobText.Link(Url) && Status is >= 100 and <= 599 ? null : "a url check needs an http or https url without credentials and a status of 100 to 599";
        return Picture is not null && JobText.Line(Picture, JobLink.MaxValue) && Passed is not null ? null : "a picture check needs picture (a path on one line) and passed";
    }
}

internal static partial class JobText
{
    public static bool Line(string? text, int max) => Words(text, max) && text!.Trim() == text && !text.Any(char.IsControl);

    public static bool Words(string? text, int max = 2000) => !string.IsNullOrWhiteSpace(text) && text.Length <= max;

    public static bool Link(string text) =>
        Line(text, 2000) && WebLink().IsMatch(text) && Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0;

    public static PoolRefusal Invalid(string message) => new(400, "invalid", message);

    public static PoolRefusal? Secret(string text) =>
        DiffScan.ScanText(text, []) is { Count: > 0 } kinds ? new PoolRefusal(422, "secret", $"a value is credential-shaped ({string.Join(", ", kinds)})") : null;

    [GeneratedRegex(@"\Ahttps?://\S+\z", RegexOptions.IgnoreCase)]
    private static partial Regex WebLink();
}
