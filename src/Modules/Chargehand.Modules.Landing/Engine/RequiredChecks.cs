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
        var ids = required.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. required, .. submitted.Where(c => !ids.Contains(c.Id))];
    }

    private static List<LandingCheck> Read(string path, string repo)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            if (new FileInfo(path).LinkTarget is not null)
                throw new InvalidOperationException("required.json is a dangling symbolic link");
            return [];      // only a file that is not there means no floor; one that is there and unreadable holds
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"required.json cannot be read: {e.GetType().Name}");
        }
        List<LandingCheck> checks = [];
        var matched = false;
        try
        {
            using var doc = JsonDocument.Parse(text);
            // A repository name is matched without case: the same repository under another spelling must not land without its floor.
            var lists = doc.RootElement.EnumerateObject().Where(p => string.Equals(p.Name, repo, StringComparison.OrdinalIgnoreCase)).ToList();
            matched = lists.Count > 0;
            checks = [.. lists.SelectMany(l => l.Value.EnumerateArray())
                .Select(c => new LandingCheck(c.GetProperty("id").GetString() ?? "", c.GetProperty("command").GetString() ?? "") { Required = true })];
            // An empty command fails on main as well, so it would be excluded as "red on main too" and the change would land with no floor.
            if (checks.Any(c => string.IsNullOrWhiteSpace(c.Id) || string.IsNullOrWhiteSpace(c.Command)))
                throw new InvalidOperationException("a required check has no id or no command");
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new InvalidOperationException($"required.json cannot be read: {e.GetType().Name}");
        }
        if (matched && checks.Count == 0)
            throw new InvalidOperationException("required.json has an empty check list for this repository");
        return checks;
    }
}
