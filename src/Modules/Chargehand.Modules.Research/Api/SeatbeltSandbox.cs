using System.Globalization;
using System.Text;
using Chargehand.Modules.Research.Internal;

namespace Chargehand.Modules.Research.Api;

/// <summary>macOS <c>sandbox-exec</c> with a generated profile: reads files everywhere except credential locations and terminals,
/// writes only in the workspace and a private temp directory, no network unless allowed (ADR 0035). Kernel facts and system
/// services are allowed by name (<see cref="MacOsAllowList"/>) and a command learns about its own processes only.
/// Apple marks <c>sandbox-exec</c> deprecated.</summary>
public sealed class SeatbeltSandbox(string? home = null) : ISandbox
{
    private readonly string _home = CredentialPaths.Real(home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public string Kind => "seatbelt";

    public async Task<SandboxResult> RunAsync(SandboxSpec spec, CancellationToken ct)
    {
        using var launch = Wrap(spec);
        return await ProcessRunner.RunAsync(launch.FileName, launch.Arguments, launch.Environment, launch.WorkingDirectory, spec.Timeout, ct);
    }

    public SandboxLaunch Wrap(SandboxSpec spec)
    {
        var temp = Directory.CreateTempSubdirectory("chargehand-sbx-");
        var work = CredentialPaths.Real(spec.WorkDirectory);
        var profile = Profile(spec with { WorkDirectory = work, WritablePaths = spec.WritablePaths?.Select(CredentialPaths.Real).ToList() }, _home, CredentialPaths.Real(temp.FullName));
        var environment = ProcessRunner.Environment(temp.FullName, spec.PassEnv, spec.Env);
        // The profile does not grant the legacy certificate service; .NET 10 can use the system's Network framework for TLS instead.
        if (spec.Network)
            environment.TryAdd("DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK", "1");
        return new SandboxLaunch("/usr/bin/sandbox-exec", ["-p", profile, "--", .. spec.Argv], environment, work, temp.FullName);
    }

    /// <summary>The profile text. Paths must already be real paths.</summary>
    internal static string Profile(SandboxSpec spec, string home, string tempDirectory)
    {
        var sb = new StringBuilder();
        sb.AppendLine("(version 1)").AppendLine("(deny default)")
            .AppendLine("(allow process-exec*)").AppendLine("(allow process-fork)").AppendLine("(allow signal (target self))")
            // Process information is granted for the sandbox's own processes only.
            .AppendLine("(deny process-info*)").AppendLine("(allow process-info* (target same-sandbox))")
            .Append("(allow sysctl-read").AppendJoin("", MacOsAllowList.Sysctls.Select(n => $" (sysctl-name \"{n}\")"))
            .AppendJoin("", MacOsAllowList.SysctlPrefixes.Select(n => $" (sysctl-name-prefix \"{n}\")")).AppendLine(")")
            .AppendLine(Lookup(MacOsAllowList.Services))
            .AppendLine("(allow ipc-posix-shm*)")
            .AppendLine("(allow file-read*)")
            // A command reads named devices, and files by their usual paths.
            .AppendLine("(deny file-read* (subpath \"/dev\") (subpath \"/System/Volumes/Data\"))")
            .AppendLine("(allow file-read-metadata (literal \"/dev\"))")
            .Append("(allow file-read* (subpath \"/dev/fd\")").AppendJoin("", MacOsAllowList.Devices.Select(d => $" (literal \"{d}\")")).AppendLine(")");
        foreach (var relative in CredentialPaths.Relative)
            sb.AppendLine(CultureInfo.InvariantCulture, $"(deny file-read* (subpath \"{Quote(Path.Combine(home, relative))}\"))");
        var writable = new[] { spec.WorkDirectory, tempDirectory }.Concat(spec.WritablePaths ?? []).Select(p => $"(subpath \"{Quote(p)}\")");
        sb.AppendLine(CultureInfo.InvariantCulture, $"(allow file-write* {string.Join(' ', writable)} (literal \"/dev/null\") (literal \"/dev/dtracehelper\"))");
        if (spec.Network)
            sb.AppendLine("(allow network*)").AppendLine(Lookup(MacOsAllowList.NetworkServices));
        return sb.ToString();
    }

    private static string Lookup(IEnumerable<string> services) =>
        $"(allow mach-lookup {string.Join(' ', services.Select(s => $"(global-name \"{s}\")"))})";

    private static string Quote(string path) => path.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
}
