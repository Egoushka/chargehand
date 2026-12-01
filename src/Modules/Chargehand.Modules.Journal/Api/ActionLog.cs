using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Chargehand.Modules.Journal.Api;

/// <summary>Writes a run's actions as <c>events/v1</c> lines and replays them.</summary>
public static class ActionLog
{
    /// <summary>The log's file name in a run's output directory.</summary>
    public const string FileName = "actions.jsonl";

    /// <summary>The schema contract each line follows.</summary>
    public const string Contract = "events/v1";

    private static readonly UTF8Encoding NoBom = new(false);

    /// <summary>The event as one line of compact JSON, without a trailing newline.</summary>
    public static string Line(ActionEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("specversion", "1.0");
            w.WriteString("id", e.Id);
            w.WriteString("source", e.Source);
            w.WriteString("type", e.Type);
            w.WriteString("subject", e.Subject);
            w.WriteString("time", e.Time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
            w.WriteString("datacontenttype", "application/json");
            w.WriteStartObject("data");
            w.WriteString("summary", e.Summary);
            if (e.InputSha256 is not null)
            {
                w.WriteString("input_sha256", e.InputSha256);
            }

            w.WriteEndObject();
            w.WriteString("correlationid", e.Run);
            w.WriteStartObject("actor");
            w.WriteString("kind", e.Source.EndsWith("/session", StringComparison.Ordinal) ? "agent" : "service");
            w.WriteString("id", e.Source);
            w.WriteString("run", e.Run);
            w.WriteEndObject();
            w.WriteString("effect", e.Effect);
            w.WriteString("scope", "run:" + e.Run);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Appends the event's line to the log in the directory, creating the file but not the directory.</summary>
    public static void Append(string directory, ActionEvent e)
    {
        var text = Line(e) + "\n";
        File.AppendAllText(Path.Combine(directory, FileName), text, NoBom);
    }

    /// <summary>One printable step per non-blank line, in file order; a line that is not an event is marked so.</summary>
    public static IEnumerable<string> Replay(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return ReplayLines(lines);
    }

    private static IEnumerable<string> ReplayLines(IEnumerable<string> lines)
    {
        var n = 0;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            n++;
            yield return Describe(n, line);
        }
    }

    private static string Describe(int n, string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var type)
                || type.ValueKind != JsonValueKind.String)
            {
                return n.ToString(CultureInfo.InvariantCulture) + " (not an event)";
            }

            var summary = "";
            if (root.TryGetProperty("data", out var data)
                && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("summary", out var s)
                && s.ValueKind == JsonValueKind.String)
            {
                summary = s.GetString()!;
            }

            return $"{n.ToString(CultureInfo.InvariantCulture)} {StringOrDash(root, "time")} {type.GetString()} {StringOrDash(root, "subject")}: {summary}";
        }
        catch (JsonException)
        {
            return n.ToString(CultureInfo.InvariantCulture) + " (not an event)";
        }
    }

    private static string StringOrDash(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "-";
}

/// <summary>The <c>runs replay</c> command: prints the steps of an <c>actions.jsonl</c>.</summary>
public static class ReplayCli
{
    /// <summary>The usage line printed on a wrong argument count.</summary>
    public const string Usage = "usage: chargehand runs replay <actions.jsonl>";

    /// <summary>Replays the file named by the one argument to output; returns 0, or 2 with a message on error.</summary>
    public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Count != 1)
        {
            error.WriteLine(Usage);
            return 2;
        }

        if (!File.Exists(args[0]))
        {
            error.WriteLine($"{args[0]}: no such file");
            return 2;
        }

        foreach (var step in ActionLog.Replay(File.ReadLines(args[0])))
        {
            output.WriteLine(step);
        }

        return 0;
    }
}
