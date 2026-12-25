using System.Text;
using System.Text.Json;

namespace Chargehand.Modules.Landing.Api;

/// <summary>The line protocol of the landing socket: one JSON object per line in, one per line out. Written and read with <see cref="Utf8JsonWriter"/> and
/// <see cref="JsonDocument"/> (no reflection). Requests: <c>submit</c> (repo, id, head, checks[{id, command}], incident, revert, machinery), <c>init</c> (repo, remote, branch),
/// <c>record</c> (repo, tree, check{id, command}, passed), <c>report</c> (id), <c>ping</c>.</summary>
public static class LandingWire
{
    public static string Result(LandResult r) => Write(w =>
    {
        w.WriteBoolean("ok", true);
        w.WriteString("id", r.Id);
        w.WriteString("outcome", r.Outcome.ToString().ToLowerInvariant());
        w.WriteString("reason", r.Reason);
        if (r.Commit is not null)
            w.WriteString("commit", r.Commit);
        Strings(w, "files", r.Files);
        w.WriteString("other_change", r.OtherChange);
        Strings(w, "failed_tests", r.FailedTests);
        Strings(w, "excluded", r.Excluded);
        w.WriteString("detail", r.Detail);
        w.WriteNumber("test_runs", r.TestRuns);
        w.WriteString("mirror", r.Mirror);
        if (r.Base is not null)
            w.WriteString("base", r.Base);
        if (r.TestsRan is { } ran)     // left out when not known, as an older service does
            w.WriteBoolean("tests_ran", ran);
    });

    public static string Ok(string? text = null) => Write(w =>
    {
        w.WriteBoolean("ok", true);
        if (text is not null)
            w.WriteString("text", text);
    });

    public static string Error(string message) => Write(w =>
    {
        w.WriteBoolean("ok", false);
        w.WriteString("error", message);
    });

    public static string Submit(LandSubmission s) => Write(w =>
    {
        w.WriteString("op", "submit");
        w.WriteString("repo", s.Repo);
        w.WriteString("id", s.Id);
        w.WriteString("head", s.Head);
        Commands(w, "checks", s.Checks);
        if (s.Derive is { Count: > 0 })
            Commands(w, "derive", s.Derive);
        if (s.Statuses.Count > 0)
            Commands(w, "statuses", s.Statuses);
        w.WriteBoolean("incident", s.Incident);
        w.WriteBoolean("revert", s.IsRevert);
        w.WriteBoolean("machinery", s.Machinery);
        if (s.BoardItemId is not null)
            w.WriteString("board_item_id", s.BoardItemId);
    });

    /// <summary>The submission a <c>submit</c> line carries, or null with the reason it is not one.</summary>
    public static LandSubmission? ParseSubmit(JsonElement e, out string error)
    {
        error = "";
        string Str(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        bool Flag(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
        var checks = ReadCommands(e, "checks");
        if (Str("repo").Length == 0 || Str("id").Length == 0 || Str("head").Length == 0)
        {
            error = "submit needs repo, id and head";
            return null;
        }
        if (Str("id").Any(c => !(char.IsLetterOrDigit(c) || c is '-' or '_' or '.')) || Str("id").Contains(".."))
        {
            error = "id is not a safe ref component";
            return null;
        }
        string? boardItemId = e.TryGetProperty("board_item_id", out var boardId) && boardId.ValueKind == JsonValueKind.String ? boardId.GetString() : null;
        return new LandSubmission(Str("repo"), Str("id"), Str("head"), checks, Flag("incident"), Flag("revert"), boardItemId, ReadCommands(e, "derive"))
        {
            Statuses = ReadCommands(e, "statuses"),
            Machinery = Flag("machinery"),
        };
    }

    private static void Commands(Utf8JsonWriter w, string name, IReadOnlyList<LandingCheck> commands)
    {
        w.WriteStartArray(name);
        foreach (var c in commands)
        {
            w.WriteStartObject();
            w.WriteString("id", c.Id);
            w.WriteString("command", c.Command);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static List<LandingCheck> ReadCommands(JsonElement e, string name)
    {
        var list = new List<LandingCheck>();
        if (e.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var c in arr.EnumerateArray())
                list.Add(new LandingCheck(Prop(c, "id"), Prop(c, "command")));
        return list;
    }

    public static string Prop(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static void Strings(Utf8JsonWriter w, string name, IReadOnlyList<string> values)
    {
        w.WriteStartArray(name);
        foreach (var v in values)
            w.WriteStringValue(v);
        w.WriteEndArray();
    }

    private static string Write(Action<Utf8JsonWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            body(w);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
