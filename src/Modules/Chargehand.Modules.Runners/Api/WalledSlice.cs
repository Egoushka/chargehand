namespace Chargehand.Modules.Runners.Api;

/// <summary>The systemd slice every container the engine starts runs under. Only a slice the host holds to part of its cores is taken, so no
/// container chargehand starts can have the whole machine; the container keeps its own limits inside it.</summary>
public static class WalledSlice
{
    public const string Default = "sessionload.slice";

    public static readonly IReadOnlyList<string> Known = [Default, "ci.slice", "batch.slice", "background.slice"];

    public static string Check(string slice) => Known.Contains(slice, StringComparer.Ordinal)
        ? slice
        : throw new ArgumentException($"cgroup slice '{slice}' is not one of {string.Join(", ", Known)}", nameof(slice));

    /// <summary><paramref name="args"/> (what follows <c>docker</c>) with the slice on a <c>run</c>; any other command as it is.</summary>
    public static IEnumerable<string> Apply(IEnumerable<string> args, string slice)
    {
        var list = args.ToList();
        if (list is ["run", ..])
            list.InsertRange(1, ["--cgroup-parent", slice]);
        return list;
    }
}
