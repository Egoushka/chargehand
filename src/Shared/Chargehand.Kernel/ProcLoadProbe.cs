using System.Globalization;

namespace Chargehand.Kernel;

/// <summary>The one-minute load average against the processors this process may use: admit while it is under, hold at or over. A host that does not say: unknown.</summary>
/// <param name="readLoadAverage">The text of the load average file; null reads the system's.</param>
/// <param name="processors">Null: the processors the runtime says this process has.</param>
public sealed class ProcLoadProbe(Func<string?>? readLoadAverage = null, int? processors = null) : ILoadProbe
{
    public string Name => "load";

    public ValueTask<LoadReading?> ReadAsync(CancellationToken ct) => ValueTask.FromResult(Read());

    /// <summary>The reading now, for a caller that cannot await (the file read is local and quick).</summary>
    public LoadReading? Read()
    {
        try
        {
            var text = readLoadAverage is null ? SystemLoadAverage() : readLoadAverage();
            return Parse(text) is { } load ? new LoadReading(load, processors ?? Environment.ProcessorCount, 1) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>The one load-average parser: Linux's "1.20 0.80 ..." or macOS's "{ 1.20 0.80 0.60 }"; null when the text has no number.</summary>
    public static double? Parse(string? text)
    {
        var first = text?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(part => part is not "{");
        return double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var load) ? load : null;
    }

    /// <summary>Linux says it in <c>/proc/loadavg</c> ("1.20 0.80 ..."); macOS has no such file and says it through <c>sysctl -n vm.loadavg</c> ("{ 1.20 0.80 0.60 }").</summary>
    private static string? SystemLoadAverage()
    {
        if (!OperatingSystem.IsMacOS())
            return File.ReadAllText("/proc/loadavg");
        using var sysctl = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("sysctl", ["-n", "vm.loadavg"]) { RedirectStandardOutput = true });
        var text = sysctl?.StandardOutput.ReadToEnd();
        sysctl?.WaitForExit();
        return sysctl?.ExitCode == 0 ? text : null;
    }
}

/// <summary>A probe over a delegate: queued CI runs, a free-model allowance, anything a host can measure.</summary>
public sealed class DelegateLoadProbe(string name, Func<CancellationToken, ValueTask<LoadReading?>> read) : ILoadProbe
{
    public string Name => name;

    public ValueTask<LoadReading?> ReadAsync(CancellationToken ct) => read(ct);
}
