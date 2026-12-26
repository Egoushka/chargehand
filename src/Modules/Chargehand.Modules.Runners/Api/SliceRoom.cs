using System.Globalization;

namespace Chargehand.Modules.Runners.Api;

/// <summary>The memory left under the walled slice's ceilings (ADR 0045, admission). The host can show room while the slice every container
/// runs under is full: past <c>memory.high</c> the kernel slows everything in it, at <c>memory.max</c> it swaps or kills. A level's ceiling is the
/// lower of the two, and the room is the least of the slice's own and of each slice above it that has one; the page cache the kernel drops
/// first (<c>inactive_file</c>) counts as room.</summary>
public static class SliceRoom
{
    /// <returns>MiB, never below 0; null where no slice on the way has a ceiling that can be read (no such cgroup, or a runner that does not see the host's).</returns>
    public static long? FreeMb(string cgroupRoot, string slice)
    {
        long? room = null;
        var directory = cgroupRoot;
        foreach (var part in WalledSlice.CgroupPath(slice).Split(Path.DirectorySeparatorChar))
        {
            directory = Path.Combine(directory, part);
            var high = Bytes(Read(directory, "memory.high"));   // "max" reads as no ceiling
            var max = Bytes(Read(directory, "memory.max"));
            var ceiling = high is { } h && max is { } m ? Math.Min(h, m) : high ?? max;
            if (ceiling is not { } limit || Bytes(Read(directory, "memory.current")) is not { } current)
                continue;
            var droppable = Read(directory, "memory.stat")?.Split('\n').FirstOrDefault(line => line.StartsWith("inactive_file ", StringComparison.Ordinal));
            var left = Math.Max(0, limit - current + (Bytes(droppable?["inactive_file ".Length..]) ?? 0)) >> 20;
            room = room is { } least ? Math.Min(least, left) : left;
        }
        return room;
    }

    private static long? Bytes(string? text) => long.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) ? bytes : null;

    private static string? Read(string directory, string file)
    {
        try
        {
            return File.ReadAllText(Path.Combine(directory, file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
