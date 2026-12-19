using System.Globalization;
using System.Text.Json;
using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Events.Api;

namespace Chargehand.Server;

/// <summary>Writes a subscription's daily share advisory into the event log as <c>chargehand.advisory.raised</c> (ADR 0111): the share never refuses a start, it only tells
/// the owner that it is over or not measurable. The caller (<see cref="RunService"/>) raises one per account, window and day; the event's id carries the same key, so a log
/// that keeps only the first of a repeated <c>(source, id)</c> (<see cref="IEventLog.AppendAsync"/>) never doubles it even across a restart.</summary>
public static class SubscriptionAdvisoryEmitter
{
    public const string Source = "chargehand/orchestrator";
    public const string Type = "chargehand.advisory.raised";

    private static readonly EventGrant Grant = new("orchestrator", Source, [], ["*"]);

    public static async Task RaiseAsync(IEventLog log, string account, SubscriptionAdvisory advisory, DateTimeOffset now, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("specversion", "1.0");
            w.WriteString("id", $"advisory-{account}-{advisory.Window}-{now.UtcDateTime:yyyy-MM-dd}");
            w.WriteString("source", Source);
            w.WriteString("type", Type);
            w.WriteString("subject", $"account/{account}");
            w.WriteString("time", now.UtcDateTime.ToString(Envelope.Format, CultureInfo.InvariantCulture));
            w.WriteString("scope", "global");
            w.WriteStartObject("data");
            w.WriteString("account", account);
            w.WriteString("window", advisory.Window);
            w.WriteString("message", advisory.Message);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        using var doc = JsonDocument.Parse(buffer.ToArray());
        var (stored, refusal) = Envelope.Check(doc.RootElement, Grant);
        if (stored is null)
            throw new InvalidOperationException($"advisory event refused: {refusal?.Code}");
        try
        {
            await log.AppendAsync([stored], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The log is a view of the advisory, not part of admission: a start never waits on it.
            Console.Error.WriteLine($"subscription advisory: {account}: {ex.GetType().Name}");
        }
    }
}
