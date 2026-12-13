using System.Text;
using System.Text.Json;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>An append-only file of flat JSON objects, one per line, whose values are strings or lists of strings. Written and read with
/// <see cref="Utf8JsonWriter"/> and <see cref="JsonDocument"/> (no reflection, so it publishes with Native AOT). A line that does not parse is skipped.</summary>
internal sealed class JsonLines(string path)
{
    private readonly object _lock = new();

    public void Append(IReadOnlyDictionary<string, string[]> record)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            foreach (var (key, values) in record)
            {
                if (values.Length == 1)
                {
                    w.WriteString(key, values[0]);
                    continue;
                }
                w.WriteStartArray(key);
                foreach (var v in values)
                    w.WriteStringValue(v);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.AppendAllText(path, Encoding.UTF8.GetString(buffer.ToArray()) + "\n");
        }
    }

    public IReadOnlyList<Dictionary<string, string[]>> ReadAll()
    {
        lock (_lock)
        {
            if (!File.Exists(path))
                return [];
            var rows = new List<Dictionary<string, string[]>>();
            foreach (var line in File.ReadAllLines(path))
            {
                var row = Parse(line);
                if (row is not null)
                    rows.Add(row);
            }
            return rows;
        }
    }

    private static Dictionary<string, string[]>? Parse(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            var row = new Dictionary<string, string[]>();
            foreach (var p in doc.RootElement.EnumerateObject())
                row[p.Name] = p.Value.ValueKind == JsonValueKind.Array ? [.. p.Value.EnumerateArray().Select(e => e.GetString() ?? "")] : [p.Value.GetString() ?? ""];
            return row;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
