using System.Text.Json;

namespace Chargehand.Modules.Forge.Api;

/// <summary>What a workflow run reports: its status, and its conclusion once completed (null while it runs or when it has none).</summary>
public sealed record WorkflowRunFact(string Status, string? Conclusion);

public partial interface IIntegrationHost
{
    /// <summary>A workflow run's status and conclusion by id. A forge that cannot read runs, or an unknown run, throws.</summary>
    Task<WorkflowRunFact> WorkflowRunAsync(RemoteRepository repository, string id, CancellationToken ct) =>
        throw new IntegrationException($"{Name} cannot read a workflow run from here");
}

public sealed partial class GitHubIntegrationHost
{
    public async Task<WorkflowRunFact> WorkflowRunAsync(RemoteRepository repository, string id, CancellationToken ct)
    {
        var text = await RestAsync(repository, HttpMethod.Get, $"{RepoPath(repository)}/actions/runs/{Uri.EscapeDataString(id)}", null, "the workflow run", ct);
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            return new WorkflowRunFact(root.GetProperty("status").GetString() ?? "",
                root.TryGetProperty("conclusion", out var conclusion) && conclusion.ValueKind == JsonValueKind.String ? conclusion.GetString() : null);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new IntegrationException($"GitHub answered with a body that is not a workflow run");
        }
    }
}
