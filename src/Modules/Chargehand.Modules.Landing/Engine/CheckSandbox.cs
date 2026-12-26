using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>Wraps one run of a check or derive step in the confinement the options ask for; does nothing without one.</summary>
internal sealed class CheckSandbox(LandingOptions options)
{
    public CheckStores? Stores => options.Confinement is { } c ? new CheckStores(c.StoreRoot) : null;

    /// <summary>The command to run instead of <paramref name="check"/>, with <paramref name="env"/> pointed at the run's own folders. Null stage:
    /// not confined, and both stay as they are.</summary>
    public (LandingCheck Check, CheckStage? Stage) Enter(LandingCheck check, string landing, string tree, Dictionary<string, string> env, params string[] writable)
    {
        if (options.Confinement is not { } c || Stores is not { } stores)
            return (check, null);
        var stage = stores.Open(landing, tree);
        env["WS_WARM_DIR"] = stage.Warm;
        env["WS_WARM_TRUSTED"] = stores.Trusted;
        env["TMPDIR"] = stage.Temp;
        List<string> under = [.. c.Launcher];
        // Every shell script writes to the null device, and a write there changes nothing.
        foreach (var path in writable.Append(stage.Warm).Append(stage.Temp).Append("/dev/null").Concat(c.Writable))
            under.AddRange(["--rw", path]);
        under.Add("--");
        return (check with { Under = under }, stage);
    }

    /// <summary>Refuses a configuration that would let a check write what it must not, and makes the folders a rule needs to exist.</summary>
    public void Start()
    {
        if (options.Confinement is not { } c)
            return;
        var own = new[] { options.Root, Path.Combine(c.StoreRoot, "trusted"), Path.Combine(c.StoreRoot, "stage") }.Select(Whole).ToArray();
        foreach (var path in c.Writable.Select(Whole))
        {
            if (own.FirstOrDefault(o => o.StartsWith(path, StringComparison.Ordinal) || path.StartsWith(o, StringComparison.Ordinal)) is { } hit)
                throw new InvalidOperationException($"a check may not write {path}: it holds or sits inside {hit}");
        }
        var configured = c.Writable.Select(Whole).Distinct(StringComparer.Ordinal).ToArray();
        // A check that may write the outer folder could swap the inner one for a link, and every later run would be refused.
        if (configured.FirstOrDefault(inner => configured.Any(outer => outer != inner && inner.StartsWith(outer, StringComparison.Ordinal))) is { } nested)
            throw new InvalidOperationException($"a check's writable folders may not sit inside one another: {nested}");
        foreach (var dir in c.Writable.Where(p => !File.Exists(p) && !p.StartsWith("/dev/", StringComparison.Ordinal)))
            Directory.CreateDirectory(dir);
        new CheckStores(c.StoreRoot).Start();
    }

    private static string Whole(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
}
