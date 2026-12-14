using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Chargehand.Onboarding;

/// <summary>
/// <c>chargehand report [--profile &lt;path&gt;] [--out &lt;file&gt;] [--stdout] [--redact &lt;term&gt;]...</c>: writes the support bundle
/// (<see cref="SupportBundle"/>) a bug report needs, as markdown ready to paste. Exit 0 even when a doctor check fails: that
/// is what the bundle is for. 2 on a usage error.
/// </summary>
public static class ReportCli
{
    public const string Usage = "usage: chargehand report [--profile <path>] [--out <file>] [--stdout] [--redact <term>]...";

    public static async Task<int> RunAsync(IReadOnlyList<string> args, string profilePath, string? runLogPath, IDoctorEnvironment doctorEnv, IReadOnlyList<string> presetAllow,
        IReportHost host, string workingDirectory, DateTimeOffset now, TextWriter output, TextWriter error, CancellationToken ct)
    {
        string? outPath = null;
        var stdout = false;
        var extra = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--profile" when i + 1 < args.Count:
                    profilePath = args[++i];
                    break;
                case "--out" when i + 1 < args.Count:
                    outPath = args[++i];
                    break;
                case "--redact" when i + 1 < args.Count:
                    extra.Add(args[++i]);
                    break;
                case "--stdout":
                    stdout = true;
                    break;
                default:
                    error.WriteLine(Usage);
                    return 2;
            }
        }
        var configured = (host.EnvironmentVariable("CHARGEHAND_REPORT_REDACT") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var context = host.Redaction with { Terms = [.. host.Redaction.Terms, .. configured, .. extra] };
        var doctor = await Doctor.RunAsync(profilePath, doctorEnv, presetAllow, ct);
        var bundle = await SupportBundle.BuildAsync(profilePath, runLogPath, doctor, host, context, ct);
        if (stdout)
        {
            output.Write(bundle);
            return 0;
        }
        outPath ??= Path.Combine(workingDirectory, $"chargehand-report-{now.UtcDateTime:yyyyMMdd-HHmmss}.md");
        await File.WriteAllTextAsync(outPath, bundle, ct);
        output.WriteLine($"wrote {outPath}");
        output.WriteLine("Read it, then paste it into the issue form's \"report\" box. Identifying values are replaced; add --redact <name> for a project or company name it should also hide.");
        return 0;
    }
}

/// <summary>The real machine.</summary>
public sealed class SystemReportHost : IReportHost
{
    public string ToolVersion { get; } = typeof(SystemReportHost).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        is [System.Reflection.AssemblyInformationalVersionAttribute v, ..] ? v.InformationalVersion.Split('+')[0] : "unknown";

    /// <summary>The short commit the build was made from (the source revision after the <c>+</c> of the informational version), or null when the build carries none.</summary>
    public string? ToolCommit { get; } = typeof(SystemReportHost).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        is [System.Reflection.AssemblyInformationalVersionAttribute v, ..] && v.InformationalVersion.Split('+') is [_, { Length: >= 7 } revision, ..] ? revision[..7] : null;

    public string Os => RuntimeInformation.OSDescription;

    public string Architecture => RuntimeInformation.OSArchitecture.ToString();

    public string DotnetVersion => RuntimeInformation.FrameworkDescription;

    public RedactionContext Redaction { get; } = new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName, []);

    public string? EnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);

    public string? ReadFile(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task<string?> BinaryVersionAsync(string binary, CancellationToken ct)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(binary, "--version") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false });
            if (process is null)
                return null;
            process.StandardInput.Close();
            var line = await process.StandardOutput.ReadLineAsync(ct);
            await process.WaitForExitAsync(ct);
            return process.ExitCode == 0 ? line?.Trim() : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
