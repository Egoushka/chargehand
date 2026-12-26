using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>A waiting change merged onto the commit that should be main by its turn: the commit and tree it would land, and whether recorded proof already
/// answers its checks.</summary>
internal sealed record Prediction(string Commit, string Tree, bool SkipChecks);

/// <summary>The checks of one waiting change, run before its turn. A result is only good for the change merged onto a main with the tree
/// <see cref="BaseTree"/>: a check may pick its tests from the diff against that main, so the merged tree alone does not say what was tested.</summary>
internal sealed class EarlyRun(LandSubmission sub, string baseTree, Prediction predicted, CancellationTokenSource ending, string mark)
{
    private readonly Dictionary<string, TaskCompletionSource<CheckRun?>> _results = sub.Checks.Select(Key).Distinct(StringComparer.Ordinal)
        .ToDictionary(k => k, _ => new TaskCompletionSource<CheckRun?>(TaskCreationOptions.RunContinuationsAsynchronously), StringComparer.Ordinal);
    private Task _work = Task.CompletedTask;

    public string Id => sub.Id;

    public string BaseTree => baseTree;

    public string Commit => predicted.Commit;

    public string Tree => predicted.Tree;

    /// <summary>A check failed, so this change is not expected to land and the ones behind it are predicted without it. A failure that names no test counts
    /// too: the change is then red or held as <c>could-not-test</c>, unless another of its checks gives a result, and that costs the ones behind only a rerun.</summary>
    public bool Red { get; private set; }

    public Task Work => _work;

    /// <summary>A file that is there while the change waits for its turn: the checks are told its path (<c>LAND_AHEAD</c>).</summary>
    public string Mark => mark;

    public void Promote() => File.Delete(mark);

    public bool IsFor(LandSubmission other, string onTree) => !ending.IsCancellationRequested && other.Id == sub.Id && other.Head == sub.Head && onTree == baseTree;

    /// <param name="run">Runs one check; null when there is nothing to reuse (a verdict is recorded already, or the check could not run).</param>
    /// <param name="ended">Called once when the last check is over, with whether one of them failed.</param>
    public void Start(Func<LandingCheck, CancellationToken, Task<CheckRun?>> run, Action<bool> ended)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(mark)!);
        File.WriteAllText(mark, "");
        _work = Task.Run(() => WorkAsync(run, ended), CancellationToken.None);
    }

    private async Task WorkAsync(Func<LandingCheck, CancellationToken, Task<CheckRun?>> run, Action<bool> ended)
    {
        try
        {
            foreach (var check in predicted.SkipChecks ? [] : sub.Checks)
            {
                var result = await run(check, ending.Token);
                Red = result is { Passed: false };
                _results[Key(check)].TrySetResult(result);
                if (Red)
                    break;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Nothing that goes wrong here is a verdict: the change's own turn runs what has no result.
        }
        finally
        {
            foreach (var r in _results.Values)
                r.TrySetResult(null);
            File.Delete(mark);
            ended(Red);
        }
    }

    /// <summary>The result of a check, waited for while it still runs; null when the landing has to run it itself.</summary>
    public Task<CheckRun?> ResultAsync(LandingCheck check, CancellationToken ct) =>
        _results.TryGetValue(Key(check), out var r) ? r.Task.WaitAsync(ct) : Task.FromResult<CheckRun?>(null);

    public void Cancel() => ending.Cancel();

    /// <summary>Ends what still runs and returns when none of its processes is left.</summary>
    public Task EndAsync()
    {
        ending.Cancel();
        return _work;
    }

    private static string Key(LandingCheck check) => $"{check.Id}\u001f{check.Command}";
}
