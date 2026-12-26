using System.Globalization;
using Chargehand.Modules.Landing.Engine;

namespace Chargehand.Modules.Landing.Api;

public sealed partial class LandingService
{
    /// <summary>After a verdict: the records made on the tree that landed move to the trusted store, and the landing's stage goes. A store that cannot be
    /// written costs a later run some reuse and nothing else, so it never changes the verdict.</summary>
    private async Task SettleStoresAsync(string repo, LandSubmission sub, LandResult result)
    {
        if (new CheckSandbox(_options).Stores is not { } stores)
            return;
        try
        {
            if (result is { Outcome: LandOutcome.Landed, Commit: { } commit })
            {
                var moved = stores.Promote(sub.Id, await OpenRepo(repo).TreeAsync(commit, CancellationToken.None));
                Ledger.Append("stage", sub.Id, sub.Repo, new Dictionary<string, string[]> { ["what"] = ["records-kept"], ["detail"] = [moved.ToString(CultureInfo.InvariantCulture)] });
            }
            stores.Drop(sub.Id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or DllNotFoundException)
        {
            Ledger.Append("stage", sub.Id, sub.Repo, new Dictionary<string, string[]> { ["what"] = ["records-lost"], ["detail"] = [e.GetType().Name] });
        }
    }
}
