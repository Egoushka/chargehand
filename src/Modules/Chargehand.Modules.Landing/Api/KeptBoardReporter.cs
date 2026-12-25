using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Chargehand.Modules.Landing.Api;

/// <summary>Leaves the board item for a red main in the landing root's <c>notices/</c>, where the next tail with a session key sends it. The service itself has no
/// key, and the item needs a check: its own <c>wh board add</c> filed one of 24 (ledger, 13 to 24 December 2026), so a red main had no
/// item and no owner.</summary>
public sealed class KeptBoardReporter(string root) : IBaselineReporter
{
    public async Task FileAsync(string repo, string check, IReadOnlyList<string> failed, string mainCommit, CancellationToken ct)
    {
        var names = string.Join(' ', failed.Select(Quote));
        string[] cmd =
        [
            "wh", "board", "add", "--kind", "task", "--work", "fix", "--tag", "red-on-main", "--priority", "high",
            "--title", $"{repo}: {failed[0]}{(failed.Count > 1 ? $" and {failed.Count - 1} more" : "")} red on main",
            "--why", "Landings leave it out until it is fixed, so nothing tells when a change breaks it further.",
            "--how", $"{string.Join(", ", failed)} fail in {check} on {mainCommit[..Math.Min(10, mainCommit.Length)]} without any change on top. Fix the cause, or remove the test with the reason.",
            "--check", $"on-main::ws land main-passes {Quote(repo)} {names}",
        ];
        var id = "red-main-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{repo} {check} {names}")))[..10];
        var dir = Directory.CreateDirectory(Path.Combine(root, "notices")).FullName;
        var tmp = Path.Combine(dir, $"{id}.{Guid.NewGuid():N}.tmp");
        await File.WriteAllTextAsync(tmp, Json(id, cmd), ct);
        File.Move(tmp, Path.Combine(dir, $"{id}.board-add.json"), overwrite: true);     // whole or not there: a tail may be reading the folder
    }

    private static string Json(string id, string[] cmd)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("id", id);
            w.WriteString("step", "board-add");
            w.WriteStartArray("cmd");
            foreach (var a in cmd)
                w.WriteStringValue(a);
            w.WriteEndArray();
            w.WriteNumber("at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>One shell word: the board runs the check through a shell, and a test's name is text from the change.</summary>
    private static string Quote(string s) => "'" + s.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
