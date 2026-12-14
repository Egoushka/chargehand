using System.Text.Json;

namespace Chargehand.Server;

/// <summary>What the plan hold keeps across a restart: the last reading with the time it was taken, the sessions, the knobs and the read times the interval comes from.</summary>
internal sealed record PlanSaved(
    double UpdatedMs, IReadOnlyList<PlanWindow> Windows, IReadOnlyList<PlanSession> Sessions, double? Pause, bool Lifted, double? CacheTtlMs,
    IReadOnlyDictionary<string, double> OpusShare, IReadOnlyList<double> Observes);

/// <summary>The plan hold's file in the state directory (<c>plan-reading.json</c>), written whole through a temp file so a crash leaves the old one. A file that cannot be read is moved aside (<c>.bad</c>)
/// and the hold starts empty, the same as before the first reading, rather than the server failing to start.</summary>
internal sealed class PlanKeep(string path)
{
    public void Save(PlanSaved s)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("updated_ms", s.UpdatedMs);
            w.WriteStartArray("windows");
            foreach (var x in s.Windows)
            {
                w.WriteStartObject();
                w.WriteString("id", x.Id);
                w.WriteNumber("used", x.Used);
                if (x.ResetsAtMs is { } r)
                    w.WriteNumber("resets_at", r);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartArray("sessions");
            foreach (var x in s.Sessions)
            {
                w.WriteStartObject();
                w.WriteString("id", x.Id);
                w.WriteBoolean("working", x.Working);
                w.WriteBoolean("has_wait", x.HasWait);
                w.WriteBoolean("typing", x.Typing);
                w.WriteNumber("updated_at", x.UpdatedAtMs);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            if (s.Pause is { } p)
                w.WriteNumber("pause_percent", p);
            w.WriteBoolean("lifted", s.Lifted);
            if (s.CacheTtlMs is { } t)
                w.WriteNumber("cache_ttl_ms", t);
            w.WriteStartObject("opus_share");
            foreach (var (k, v) in s.OpusShare)
                w.WriteNumber(k, v);
            w.WriteEndObject();
            w.WriteStartArray("observes");
            foreach (var o in s.Observes)
                w.WriteNumberValue(o);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        try
        {
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, stream.ToArray());
            File.Move(tmp, path, overwrite: true);
        }
        catch (IOException)
        {
            // The answer is still right; only the restart copy is stale. The next reading writes it again.
        }
    }

    public PlanSaved? Load()
    {
        if (!File.Exists(path))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var r = doc.RootElement;
            return new(
                r.GetProperty("updated_ms").GetDouble(),
                [.. r.GetProperty("windows").EnumerateArray().Select(x => new PlanWindow(x.GetProperty("id").GetString()!, x.GetProperty("used").GetDouble(), x.TryGetProperty("resets_at", out var v) ? v.GetDouble() : null))],
                [.. r.GetProperty("sessions").EnumerateArray().Select(x => new PlanSession(x.GetProperty("id").GetString()!, x.GetProperty("working").GetBoolean(), x.GetProperty("has_wait").GetBoolean(), x.GetProperty("typing").GetBoolean(), x.GetProperty("updated_at").GetDouble()))],
                r.TryGetProperty("pause_percent", out var p) ? p.GetDouble() : null,
                r.GetProperty("lifted").GetBoolean(),
                r.TryGetProperty("cache_ttl_ms", out var t) ? t.GetDouble() : null,
                r.GetProperty("opus_share").EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetDouble(), StringComparer.Ordinal),
                [.. r.GetProperty("observes").EnumerateArray().Select(x => x.GetDouble())]);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or IOException)
        {
            try
            {
                File.Move(path, path + ".bad", overwrite: true);
            }
            catch (IOException)
            {
                // Nothing more to do: the hold starts empty either way.
            }
            return null;
        }
    }
}
