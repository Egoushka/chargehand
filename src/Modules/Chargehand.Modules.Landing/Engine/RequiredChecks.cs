using System.Text.Json;
using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>The checks a repository's landings always run, held by the service in <c>required.json</c> under its root
/// (<c>{"owner/name": [{"id": "...", "command": "..."}]}</c>), never taken from the submitter: a submission with no checks, or with a required id whose
/// command it rewrote to <c>true</c>, still runs the service's command. What the submitter adds on top is run as well. A repository the file does not
/// name has no floor; a file that cannot be read stops the landing (held), since landing without the floor is the thing it exists to prevent.</summary>
internal static class RequiredChecks
{
    public static IReadOnlyList<LandingCheck> Merge(string root, string repo, IReadOnlyList<LandingCheck> submitted)
    {
        var required = Read(Path.Combine(root, "required.json"), repo);
        if (required.Count == 0)
            return submitted;
        var ids = required.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        return [.. required, .. submitted.Where(c => !ids.Contains(c.Id))];
    }

    private static List<LandingCheck> Read(string path, string repo)
    {
        if (!File.Exists(path))
            return [];
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty(repo, out var list))
                return [];
            return [.. list.EnumerateArray().Select(c => new LandingCheck(c.GetProperty("id").GetString() ?? "", c.GetProperty("command").GetString() ?? ""))];
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new InvalidOperationException($"required.json cannot be read: {e.GetType().Name}");
        }
    }
}
