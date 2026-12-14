using System.Globalization;
using System.Text;

namespace Chargehand.Onboarding;

/// <summary><c>chargehand doctor [--profile &lt;path&gt;]</c>: one line per check, <c>ok</c>, <c>warn</c> or <c>fail</c> with the fix. Exit 0 when no check fails, 1 when one does,
/// 2 on a usage error. It needs no working profile: a profile that does not load is its first failing line. With a report host (the
/// command line passes one) the output is a paste-able report with Tool, Platform, Configuration and Checks sections, redacted like
/// <c>chargehand report</c>; it is written to the terminal and sent nowhere.</summary>
public static class DoctorCli
{
    public const string Usage = "usage: chargehand doctor [--profile <path>]";

    /// <param name="profilePath">The path the global profile option or environment names; <c>--profile</c> after the command wins.</param>
    /// <param name="host">What the report reads from the machine; null prints the check lines alone.</param>
    public static async Task<int> RunAsync(IReadOnlyList<string> args, string profilePath, IDoctorEnvironment env, IReadOnlyList<string> presetAllow, TextWriter output, TextWriter error, CancellationToken ct, IReportHost? host = null)
    {
        if (args is ["--profile", var path])
            profilePath = path;
        else if (args.Count > 0)
        {
            error.WriteLine(Usage);
            return 2;
        }
        var results = await Doctor.RunAsync(profilePath, env, presetAllow, ct);
        if (host is null)
        {
            foreach (var result in results)
                output.WriteLine(Doctor.Format(result));
        }
        else
            output.Write(Report(profilePath, results, host));
        return Doctor.ExitCode(results);
    }

    private static string Report(string profilePath, IReadOnlyList<CheckResult> results, IReportHost host)
    {
        var text = new StringBuilder();
        text.AppendLine("## Tool");
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- chargehand {host.ToolVersion}"));
        text.AppendLine();
        text.AppendLine("## Platform");
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- os {host.Os} {host.Architecture}"));
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- dotnet {host.DotnetVersion}"));
        text.AppendLine();
        text.AppendLine("## Configuration");
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- profile {profilePath}"));
        foreach (var name in SupportBundle.Variables)
            text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- {name} {(string.IsNullOrEmpty(host.EnvironmentVariable(name)) ? "is not set" : "is set")}"));
        text.AppendLine();
        text.AppendLine("## Checks");
        foreach (var result in results)
            text.AppendLine(Doctor.Format(result));
        var (_, hidden) = SupportBundle.ProfileView(host.ReadFile(profilePath));
        // A credential's value is never printed above; it is also a term to hide, so a check message that quotes it is masked too.
        var values = SupportBundle.Variables.Select(host.EnvironmentVariable).Where(v => !string.IsNullOrEmpty(v)).Select(v => v!);
        var body = text.ToString();
        foreach (var value in hidden.Where(h => h.Length >= 3).OrderByDescending(h => h.Length))
        {
            // A secret item name also shows as the environment variable doctor suggests (acme-key -> ACME_KEY): hide both forms.
            foreach (var form in new[] { value, value.Replace('-', '_').ToUpperInvariant() })
                body = body.Replace(form, "<hidden>", StringComparison.OrdinalIgnoreCase);
        }
        return BundleRedactor.Text(body, host.Redaction with { Terms = [.. hidden.OrderByDescending(h => h.Length), .. values, .. host.Redaction.Terms] });
    }
}
