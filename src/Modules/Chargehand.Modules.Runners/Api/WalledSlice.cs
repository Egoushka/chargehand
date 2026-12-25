namespace Chargehand.Modules.Runners.Api;

/// <summary>The systemd slice every container the engine starts runs under. Only a slice the host holds to part of its cores is taken, so no
/// container chargehand starts can have the whole machine; the container keeps its own limits inside it. The default is the child of
/// <c>sessionload.slice</c> that the host gives its own memory ceiling, so the pool cannot use up the room of the work beside it.</summary>
public static class WalledSlice
{
    public const string Default = "sessionload-runs.slice";

    /// <summary>Unattended runs die before anything a person waits on when the whole box runs out of memory.</summary>
    private const string OomScoreAdj = "900";

    public static readonly IReadOnlyList<string> Known = [Default, "sessionload.slice", "ci.slice", "batch.slice", "background.slice"];

    public static string Check(string slice) => Known.Contains(slice, StringComparer.Ordinal)
        ? slice
        : throw new ArgumentException($"cgroup slice '{slice}' is not one of {string.Join(", ", Known)}", nameof(slice));

    /// <summary>The cgroup directory of a slice under the root: systemd nests <c>a-b.slice</c> inside <c>a.slice</c>.</summary>
    public static string CgroupPath(string slice)
    {
        var parts = slice[..^".slice".Length].Split('-');
        return Path.Combine([.. parts.Select((_, i) => string.Join('-', parts[..(i + 1)]) + ".slice")]);
    }

    /// <summary><paramref name="args"/> (what follows <c>docker</c>) with the slice and the out-of-memory score on a <c>run</c>; any other command as it is.</summary>
    public static IEnumerable<string> Apply(IEnumerable<string> args, string slice)
    {
        var list = args.ToList();
        if (list is ["run", ..])
            list.InsertRange(1, ["--cgroup-parent", slice, "--oom-score-adj", OomScoreAdj]);
        return list;
    }
}
