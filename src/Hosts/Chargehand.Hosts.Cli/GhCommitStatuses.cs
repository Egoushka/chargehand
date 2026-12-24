using System.Diagnostics;
using Chargehand.Modules.Landing.Api;

namespace Chargehand.Hosts.Cli;

/// <summary>Commit statuses through <c>gh</c>, which holds the credential.</summary>
internal sealed class GhCommitStatuses : ILandingStatuses
{
    public async Task PostAsync(string repo, string commit, IReadOnlyList<LandingCheck> statuses, CancellationToken ct)
    {
        foreach (var status in statuses)
        {
            var start = new ProcessStartInfo("gh") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "api", "-X", "POST", $"repos/{repo}/statuses/{commit}", "-f", "state=success", "-f", "context=" + status.Id, "-f", "description=" + status.Command })
                start.ArgumentList.Add(arg);
            using var gh = Process.Start(start) ?? throw new InvalidOperationException("could not start gh");
            var output = gh.StandardOutput.ReadToEndAsync(ct);
            var error = await gh.StandardError.ReadToEndAsync(ct);
            await output;
            await gh.WaitForExitAsync(ct);
            if (gh.ExitCode != 0)
                throw new InvalidOperationException($"{status.Id}: {error.Trim()}");
        }
    }
}
