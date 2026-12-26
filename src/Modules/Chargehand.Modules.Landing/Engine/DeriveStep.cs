using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>What the derive commands came to: the integration to go on with (the merged commit, or the commit they added on top of it), or a verdict.</summary>
internal sealed record DeriveOutcome(Integration Merged, LandResult? Verdict);

/// <summary>Runs a submission's derive commands on a checkout of the merged commit, before the scan and the checks, so files generated from the change
/// (an index, a map, a rendered page) land in the same landing as the change that moved them. A command that has something to say commits it; when
/// the checkout's head moved, that commit is what lands (scanned and checked like the rest). Nothing moved: the landing goes on as it was.
/// A command that fails rejects the landing with its output; an infra error holds it.</summary>
internal sealed class DeriveStep(LandingOptions options, ICheckRunner runner, LandingLedger ledger)
{
    public async Task<DeriveOutcome> RunAsync(ServiceRepo repo, LandSubmission sub, string main, Integration merged, CancellationToken ct, string label = "merged")
    {
        if (sub.Derive is not { Count: > 0 })
            return new DeriveOutcome(merged, null);
        var dir = await repo.CheckoutAsync(options.Root, sub.Repo, merged.Commit!, label, ct);
        var env = new Dictionary<string, string>
        {
            ["LAND_REPO"] = sub.Repo,
            ["LAND_BASE"] = main,
            ["LAND_HEAD"] = merged.Commit!,
            ["LAND_TREE"] = merged.Tree!,
            ["GIT_AUTHOR_NAME"] = options.CommitterName,
            ["GIT_AUTHOR_EMAIL"] = options.CommitterEmail,
            ["GIT_COMMITTER_NAME"] = options.CommitterName,
            ["GIT_COMMITTER_EMAIL"] = options.CommitterEmail,
        };
        // A derive step runs the change's own code, like a check, and commits: it also writes the checkout's git directory and the store's objects.
        var sandbox = new CheckSandbox(options);
        var admin = repo.AdminDirOf(dir) ?? throw new InvalidOperationException("the derive checkout is not one the store made");
        foreach (var step in sub.Derive)
        {
            var (confined, stage) = sandbox.Enter(step, sub.Id, merged.Tree!, env, dir, admin, Path.Combine(repo.Dir, "objects"));
            CheckRun run;
            try
            {
                run = await runner.RunAsync(dir, confined, env, ct);
            }
            finally
            {
                if (stage is not null)
                    CheckStores.Close(stage, passed: false);   // nothing a derive step records counts
            }
            if (!run.Passed)
            {
                var held = run.Infra is not null;
                return new DeriveOutcome(merged, new LandResult(sub.Id, held ? LandOutcome.Held : LandOutcome.Rejected, held ? "infra" : "derive", null, [], "", [], [],
                    $"derive {step.Id} failed" + (run.Tail.Length > 0 ? "\n" + run.Tail : ""), 0, "none"));
            }
        }
        if (repo.AdminDirOf(dir) != admin)
            return new DeriveOutcome(merged, new LandResult(sub.Id, LandOutcome.Rejected, "derive", null, [], "", [], [], "a derive step changed the checkout's git files", 0, "none"));
        var head = (await ServiceRepo.InCheckoutAsync(admin, dir, ct, "rev-parse", "HEAD")).Stdout.Trim();
        if (head == merged.Commit)
            return new DeriveOutcome(merged, null);
        if (!label.StartsWith("ahead-", StringComparison.Ordinal))    // an early run of the same commands is not this landing's derive stage
            ledger.Append("stage", sub.Id, sub.Repo, new Dictionary<string, string[]> { ["what"] = ["derived"], ["detail"] = [string.Join(", ", sub.Derive.Select(d => d.Id))] });
        return new DeriveOutcome(new Integration(head, await repo.TreeAsync(head, ct), [], false), null);
    }
}
