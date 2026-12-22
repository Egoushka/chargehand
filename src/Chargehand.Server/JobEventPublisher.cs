using System.Globalization;
using System.Text.Json;
using Chargehand.Modules.Events.Api;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>Copies the pool's job state changes (ADR 0113) into the event log. The pool writes a change in the transaction that made it and this sends what is not marked sent, so a crash
/// between the two sends it again, and the log keeps the first of a repeated (source, id). An event carries ids and states only: the ask, the goal and the reason stay in the pool.</summary>
internal sealed class JobEventPublisher(SqlitePoolStore store, IEventLog events, Action<string> log)
{
    public const string Source = "chargehand/pool";
    public const string CreatedType = "chargehand.job.created";
    public const string StateChangedType = "chargehand.job.state_changed";

    private const int Batch = 200;

    private static readonly EventGrant Grant = new("pool", Source, [], ["*"]);

    public async Task PublishAsync(CancellationToken ct)
    {
        while (await store.UnpublishedJobEventsAsync(Batch, ct).ConfigureAwait(false) is { Count: > 0 } changes)
        {
            var batch = new List<NewEvent>(changes.Count);
            foreach (var change in changes)
            {
                var (stored, refusal) = Check(change);
                if (stored is not null)
                    batch.Add(stored);
                else
                    // Marked sent below: the same change would be refused every time and hold back every later one.
                    log($"pool: event {change.Seq} of job {change.Job} was refused: {refusal?.Code}");
            }
            if (batch.Count > 0)
                await events.AppendAsync(batch, ct).ConfigureAwait(false);
            await store.MarkPublishedAsync([.. changes.Select(c => c.Seq)], ct).ConfigureAwait(false);
        }
    }

    private static (NewEvent? Event, EventRefusal? Refusal) Check(JobEvent change)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("specversion", "1.0");
            // The job's id is in it: a pool file made anew counts from 1 again.
            w.WriteString("id", string.Create(CultureInfo.InvariantCulture, $"{change.Job}-{change.Seq}"));
            w.WriteString("source", Source);
            w.WriteString("type", change.From is null ? CreatedType : StateChangedType);
            w.WriteString("subject", $"job/{change.Job}");
            w.WriteString("correlationid", change.Job);
            w.WriteString("time", change.At.UtcDateTime.ToString(Envelope.Format, CultureInfo.InvariantCulture));
            w.WriteString("scope", "global");
            w.WriteStartObject("data");
            w.WriteString("job", change.Job);
            w.WriteString("item", change.Item);
            if (change.From is { } from)
                w.WriteString("from", JobMachine.Text(from));
            w.WriteString("to", JobMachine.Text(change.To));
            w.WriteEndObject();
            w.WriteEndObject();
        }
        using var doc = JsonDocument.Parse(buffer.ToArray());
        return Envelope.Check(doc.RootElement, Grant);
    }
}
