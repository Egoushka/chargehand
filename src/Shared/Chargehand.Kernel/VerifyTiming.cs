using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Chargehand.Kernel;

/// <summary>How long chargehand's own verification of a branch may run: what the repository's earlier verifications took, widened by how loaded the host is now; with no history, what the live
/// host's cores say. There is no number to set, and a repository whose tests grow gets a longer allowance from the runs themselves.</summary>
/// <param name="path">The history file, one line per passed verification; null keeps none (the allowance then comes from the host alone).</param>
/// <param name="host">The host's load and cores now; null reads the system's.</param>
public sealed class VerifyTiming(string? path = null, Func<LoadReading>? host = null)
{
    /// <summary>The allowance for a repository: the slowest earlier pass plus the spread between its slowest and fastest (a lone or all-equal history has no spread, so the slowest again), times how many
    /// times over the host's cores are asked for. No history: one minute per core of the host, times the same.</summary>
    public static TimeSpan Derive(IReadOnlyList<TimeSpan> history, LoadReading host)
    {
        var cores = Math.Max(1, host.Capacity);
        var contention = Math.Max(1, host.Used / cores);
        TimeSpan basis;
        if (history.Count == 0)
            basis = TimeSpan.FromMinutes(cores);
        else
        {
            var (slowest, fastest) = (history.Max(), history.Min());
            basis = slowest + (slowest > fastest ? slowest - fastest : slowest);
        }
        return TimeSpan.FromSeconds(Math.Ceiling(basis.TotalSeconds * contention));
    }

    /// <summary>The allowance for the repository named <paramref name="repository"/> (any stable text, such as its remote; only a hash of it is kept).</summary>
    public TimeSpan For(string repository) => Derive(Recent(repository), (host ?? Live)());

    /// <summary>Notes how long a passed verification took; a failed or timed-out one says nothing about how long a good run takes.</summary>
    public void Record(string repository, TimeSpan took)
    {
        if (path is null)
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.AppendAllText(path, string.Create(CultureInfo.InvariantCulture, $"{Key(repository)} {took.TotalSeconds:0.###}\n"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A history that cannot be written only leaves the next allowance to the host.
        }
    }

    private List<TimeSpan> Recent(string repository)
    {
        List<TimeSpan> found = [];
        if (path is null || !File.Exists(path))
            return found;
        var key = Key(repository);
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                var parts = line.Split(' ');
                if (parts.Length == 2 && parts[0] == key && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
                    found.Add(TimeSpan.FromSeconds(seconds));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        return found;
    }

    private static string Key(string repository) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(repository)))[..16];

    /// <summary>The CPU time measured since the last look (the window the run gates share), capped by the one-minute load average, against the cores the kernel lists.</summary>
    private static LoadReading Live()
    {
        var cores = Environment.ProcessorCount;
        var load = new ProcLoadProbe().ReadAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult();
        var used = ProcCpuProbe.Shared.Read()?.Used is { } measured && load is { } l ? Math.Min(l.Used, measured) : load?.Used ?? 0;
        return new LoadReading(used, load?.Capacity ?? cores);
    }
}
