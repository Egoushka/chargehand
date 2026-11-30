using System.Text;
using System.Text.Json;

namespace Chargehand.Modules.Accounts.Api;

/// <summary>One model call, free or paid (ADR 0104). The fields match the workspace's call ledger, so its tools read the file.</summary>
public sealed record CallRow(string CallId, string ConsumerId, string Class, string Model, bool Free, string Reason, long TokensIn, long TokensOut, string Outcome = "pending")
{
    public static readonly IReadOnlyList<string> Outcomes = ["pending", "used", "discarded", "failed", "rerun-paid"];
}

/// <summary>Appends one JSON line per call to the configured file; no file configured: nothing is written. A call without a consumer id is refused.</summary>
public sealed class CallLedger(string? path, TimeProvider? clock = null)
{
    private static readonly object Gate = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public bool On => !string.IsNullOrWhiteSpace(path);

    public void Append(CallRow row)
    {
        if (string.IsNullOrWhiteSpace(row.ConsumerId))
            throw new ArgumentException("a call needs a consumer id (the run, task, PR or issue that asked for it)", nameof(row));
        if (!CallRow.Outcomes.Contains(row.Outcome))
            throw new ArgumentException($"outcome {row.Outcome} is not one of {string.Join(", ", CallRow.Outcomes)}", nameof(row));
        if (!row.Free && !PaidReasons.IsValid(row.Reason))
            throw new ArgumentException("a paid call needs a reason: " + string.Join(", ", PaidReasons.All) + " or stated:<why>", nameof(row));
        if (row.Free && row.Reason is not ("first-try" or "fallback"))
            throw new ArgumentException("a free call's reason is first-try or fallback", nameof(row));
        if (!On)
            return;
        var line = Line(row, _clock.GetUtcNow().ToUnixTimeSeconds());
        lock (Gate)
        {
            if (Path.GetDirectoryName(Path.GetFullPath(path!)) is { Length: > 0 } dir)
                Directory.CreateDirectory(dir);
            File.AppendAllText(path!, line + "\n");
        }
    }

    internal static string Line(CallRow row, long time)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("t", time);
            w.WriteString("call", row.CallId);
            w.WriteString("consumer", row.ConsumerId.Trim());
            w.WriteString("asker", "chargehand");
            w.WriteString("class", row.Class);
            w.WriteString("model", row.Model);
            w.WriteString("provider", row.Model.Contains('/', StringComparison.Ordinal) ? row.Model[..row.Model.LastIndexOf('/')] : row.Model);
            w.WriteString("kind", row.Free ? "free" : "paid");
            w.WriteString("reason", row.Reason);
            w.WriteNumber("tokens_in", row.TokensIn);
            w.WriteNumber("tokens_out", row.TokensOut);
            w.WriteString("outcome", row.Outcome);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
