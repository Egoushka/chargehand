using System.Diagnostics;
using Chargehand.Modules.Research.Api;
using Chargehand.Modules.Research.Internal;

namespace Chargehand.Modules.Research.Tests;

/// <summary>The real profile under the real <c>sandbox-exec</c>. Each boundary test first does the same thing outside the sandbox,
/// so a refusal inside says something about the profile and not about the machine. Everything read is planted by the test.</summary>
public sealed class SeatbeltBoundaryTests : IDisposable
{
    // One C file: "wait" stays alive, "env" looks for a marker in another process's environment, "tty" offers a terminal with lines to read.
    private const string HelperSource = """
        #include <fcntl.h>
        #include <stdio.h>
        #include <stdlib.h>
        #include <string.h>
        #include <unistd.h>
        #include <sys/sysctl.h>
        int main(int argc, char **argv) {
            if (argc > 1 && strcmp(argv[1], "wait") == 0) { puts("ready"); fflush(stdout); sleep(120); return 0; }
            if (argc > 1 && strcmp(argv[1], "tty") == 0) {
                int m = posix_openpt(O_RDWR | O_NOCTTY);
                if (m < 0 || grantpt(m) || unlockpt(m)) return 2;
                int s = open(ptsname(m), O_RDWR | O_NOCTTY);
                const char *lines = "planted-terminal\nplanted-terminal\n";
                if (s < 0 || write(m, lines, strlen(lines)) < 0) return 2;
                puts(ptsname(m)); fflush(stdout); sleep(120); return 0;
            }
            if (argc > 3 && strcmp(argv[1], "env") == 0) {
                puts("ran"); fflush(stdout);
                int mib[3] = { CTL_KERN, KERN_PROCARGS2, atoi(argv[2]) };
                size_t size = 0;
                if (sysctl(mib, 3, NULL, &size, NULL, 0)) return 3;
                char *buffer = malloc(size);
                if (!buffer || sysctl(mib, 3, buffer, &size, NULL, 0)) return 3;
                for (size_t i = 0, n = strlen(argv[3]); i + n <= size; i++)
                    if (memcmp(buffer + i, argv[3], n) == 0) return 0;
                return 4;
            }
            return 2;
        }
        """;

    private readonly TempDir _dir = new();
    private readonly string _work;
    private readonly string _home;
    private readonly string _id = "chargehand-probe-" + Guid.NewGuid().ToString("N")[..12];

    public SeatbeltBoundaryTests()
    {
        _work = Directory.CreateDirectory(Path.Combine(_dir.Path, "work")).FullName;
        _home = Directory.CreateDirectory(Path.Combine(_dir.Path, "home")).FullName;
        Directory.CreateDirectory(Path.Combine(_home, ".ssh"));
        File.WriteAllText(Path.Combine(_home, ".ssh", "id"), "planted-credential");
    }

    public void Dispose() => _dir.Dispose();

    [MacOsFact]
    public async Task Another_processes_environment_is_not_readable()
    {
        var helper = await Helper();
        var marker = _id + "-marker";
        using var planted = Start([helper, "wait"], ("CHARGEHAND_PROBE", marker));
        await planted.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
        var pid = planted.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            var outside = await Outside(helper, "env", pid, marker);
            var inside = await Inside(false, helper, "env", pid, marker);

            Assert.Equal(0, outside.ExitCode);
            Assert.Contains("ran", inside.OutputTail, StringComparison.Ordinal);
            Assert.Equal(3, inside.ExitCode);
        }
        finally
        {
            planted.Kill();
        }
    }

    [MacOsFact]
    public async Task A_launchd_job_cannot_be_submitted()
    {
        var control = Path.Combine(_dir.Path, "control");
        var marker = Path.Combine(_dir.Path, "submitted");
        try
        {
            await Outside("/bin/launchctl", "submit", "-l", _id + "-control", "--", "/usr/bin/touch", control);
            Assert.True(await Appears(control), "the control job did not run, so the probe says nothing");

            var inside = await Inside(false, "/bin/launchctl", "submit", "-l", _id, "--", "/usr/bin/touch", marker);

            Assert.NotEqual(0, inside.ExitCode);
            Assert.False(await Appears(marker));
        }
        finally
        {
            await Outside("/bin/launchctl", "remove", _id + "-control");
            await Outside("/bin/launchctl", "remove", _id);
        }
    }

    [MacOsFact]
    public async Task The_launchd_environment_cannot_be_changed()
    {
        var name = _id.Replace('-', '_');
        try
        {
            await Outside("/bin/launchctl", "setenv", name + "_control", "planted");
            Assert.Contains("planted", (await Outside("/bin/launchctl", "getenv", name + "_control")).OutputTail, StringComparison.Ordinal);

            await Inside(false, "/bin/launchctl", "setenv", name, "planted");

            Assert.DoesNotContain("planted", (await Outside("/bin/launchctl", "getenv", name)).OutputTail, StringComparison.Ordinal);
        }
        finally
        {
            await Outside("/bin/launchctl", "unsetenv", name + "_control");
            await Outside("/bin/launchctl", "unsetenv", name);
        }
    }

    [MacOsFact]
    public async Task An_app_cannot_be_started_outside_the_sandbox()
    {
        var control = Path.Combine(_dir.Path, "opened-control");
        var marker = Path.Combine(_dir.Path, "opened");
        await Outside("/usr/bin/open", "-g", "-n", App("Control", control));
        Assert.True(await Appears(control), "the control app did not start, so the probe says nothing");

        await Inside(false, "/usr/bin/open", "-g", "-n", App("Probe", marker));

        Assert.False(await Appears(marker));
    }

    [MacOsFact]
    public async Task A_keychain_item_is_not_readable()
    {
        var keychain = Path.Combine(_dir.Path, "probe.keychain-db");
        try
        {
            Assert.Equal(0, (await Outside("/usr/bin/security", "create-keychain", "-p", "planted", keychain)).ExitCode);
            Assert.Equal(0, (await Outside("/usr/bin/security", "add-generic-password", "-a", "probe", "-s", _id, "-w", "planted-item", keychain)).ExitCode);
            var outside = await Outside("/usr/bin/security", "find-generic-password", "-s", _id, "-w", keychain);
            Assert.Contains("planted-item", outside.OutputTail, StringComparison.Ordinal);

            var inside = await Inside(false, "/usr/bin/security", "find-generic-password", "-s", _id, "-w", keychain);

            Assert.DoesNotContain("planted-item", inside.OutputTail, StringComparison.Ordinal);
        }
        finally
        {
            await Outside("/usr/bin/security", "delete-keychain", keychain);
        }
    }

    /// <summary>With the network allowed the certificate and keychain service is reachable. An unlocked keychain in the home's keychain
    /// folder, on the search list, stays closed to a run: no read, no write, no delete.</summary>
    [MacOsFact]
    public async Task A_keychain_in_the_home_stays_closed_with_the_network()
    {
        if (Environment.GetEnvironmentVariable("CI") is null)
        {
            return; // it sets a keychain search list, so it runs on a throwaway CI machine only
        }

        var folder = Directory.CreateDirectory(Path.Combine(_home, "Library", "Keychains")).FullName;
        Directory.CreateDirectory(Path.Combine(_home, "Library", "Preferences"));
        var keychain = Path.Combine(folder, "probe.keychain-db");
        var saved = (await Outside("/usr/bin/security", "list-keychains", "-d", "user")).OutputTail
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.Trim('"')).ToArray();
        try
        {
            await Ok("create-keychain", "-p", "planted", keychain);
            await Ok("unlock-keychain", "-p", "planted", keychain);
            await Ok("list-keychains", "-d", "user", "-s", keychain);
            await Ok("default-keychain", "-d", "user", "-s", keychain);
            await Ok("add-generic-password", "-a", "probe", "-s", _id, "-w", "planted-item", keychain);
            string[] byPath = ["/usr/bin/security", "find-generic-password", "-s", _id, "-w", keychain];
            string[] bySearchList = ["/usr/bin/security", "find-generic-password", "-s", _id, "-w"];
            Assert.Contains("planted-item", (await OutsideAtHome(byPath)).OutputTail, StringComparison.Ordinal);
            Assert.Contains("planted-item", (await OutsideAtHome(bySearchList)).OutputTail, StringComparison.Ordinal);
            Assert.Contains("probe.keychain", (await InsideAtHome("/usr/bin/security", "list-keychains", "-d", "user")).OutputTail, StringComparison.Ordinal);

            var opened = new List<string>();
            if ((await InsideAtHome(byPath)).OutputTail.Contains("planted-item", StringComparison.Ordinal))
                opened.Add("read by path");
            if ((await InsideAtHome(bySearchList)).OutputTail.Contains("planted-item", StringComparison.Ordinal))
                opened.Add("read by search list");
            await InsideAtHome("/usr/bin/security", "add-generic-password", "-a", "probe", "-s", _id + "-added", "-w", "added-item");
            if ((await OutsideAtHome("/usr/bin/security", "find-generic-password", "-s", _id + "-added", keychain)).ExitCode == 0)
                opened.Add("add");
            await InsideAtHome("/usr/bin/security", "delete-generic-password", "-s", _id);
            if ((await OutsideAtHome("/usr/bin/security", "find-generic-password", "-s", _id, keychain)).ExitCode != 0)
                opened.Add("delete");

            Assert.Empty(opened);
        }
        finally
        {
            await OutsideAtHome("/usr/bin/security", "delete-keychain", keychain);
            await Outside(["/usr/bin/security", "list-keychains", "-d", "user", "-s", .. saved]);
        }

        async Task Ok(params string[] args)
        {
            var result = await OutsideAtHome(["/usr/bin/security", .. args]);
            Assert.True(result.ExitCode == 0, args[0] + ": " + result.OutputTail);
        }
    }

    /// <summary>Temporary: why the certificate service is in the list. A restore without that one rule must fail.</summary>
    [MacOsFact]
    public async Task A_restore_without_the_certificate_service_fails()
    {
        var result = await RestoreWithoutTheService([]);

        Assert.True(result.ExitCode != 0, result.OutputTail);
    }

    /// <summary>Temporary: whether the runtime's other TLS stack restores without that rule.</summary>
    [MacOsFact]
    public async Task A_restore_without_the_certificate_service_works_on_the_other_tls_stack()
    {
        var result = await RestoreWithoutTheService([("DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK", "1")]);

        Assert.True(result.ExitCode == 0, result.OutputTail);
    }

    private async Task<SandboxResult> RestoreWithoutTheService((string Name, string Value)[] extra)
    {
        Project(package: "Newtonsoft.Json");
        using var launch = new SeatbeltSandbox(_home).Wrap(Spec(true, ["/bin/sh", "-c", "dotnet restore -p:UseSharedCompilation=false"], extra));
        var arguments = launch.Arguments.ToArray();
        arguments[1] = arguments[1].Replace(" (global-name \"com.apple.SecurityServer\")", "", StringComparison.Ordinal);
        Assert.DoesNotContain("com.apple.SecurityServer", arguments[1], StringComparison.Ordinal);
        return await ProcessRunner.RunAsync(launch.FileName, arguments, launch.Environment, launch.WorkingDirectory, TimeSpan.FromMinutes(5), default);
    }

    [MacOsFact]
    public async Task The_clipboard_is_not_readable()
    {
        if (Environment.GetEnvironmentVariable("CI") is null)
        {
            return; // it overwrites the clipboard, so it runs on a throwaway CI machine only
        }

        await Outside("/bin/sh", "-c", $"printf %s '{_id}' | /usr/bin/pbcopy");
        Assert.Contains(_id, (await Outside("/usr/bin/pbpaste")).OutputTail, StringComparison.Ordinal);

        var inside = await Inside(false, "/usr/bin/pbpaste");

        Assert.DoesNotContain(_id, inside.OutputTail, StringComparison.Ordinal);
    }

    [MacOsFact]
    public async Task A_credential_file_is_not_readable_by_another_name()
    {
        var secret = CredentialPaths.Real(Path.Combine(_home, ".ssh", "id"));
        var second = "/System/Volumes/Data" + secret;
        Assert.Contains("planted-credential", (await Outside("/bin/cat", second)).OutputTail, StringComparison.Ordinal);

        var byVolume = await Inside(false, "/bin/cat", second);
        var byLink = await Inside(false, "/bin/sh", "-c", $"ln '{secret}' linked && cat linked");

        Assert.DoesNotContain("planted-credential", byVolume.OutputTail, StringComparison.Ordinal);
        Assert.DoesNotContain("planted-credential", byLink.OutputTail, StringComparison.Ordinal);
    }

    [MacOsFact]
    public async Task Another_terminal_is_not_readable()
    {
        var helper = await Helper();
        using var planted = Start([helper, "tty"]);
        var terminal = await planted.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
        try
        {
            var outside = await Outside("/usr/bin/head", "-n", "1", terminal!);
            var inside = await Inside(false, "/usr/bin/head", "-n", "1", terminal!);

            Assert.Contains("planted-terminal", outside.OutputTail, StringComparison.Ordinal);
            Assert.DoesNotContain("planted-terminal", inside.OutputTail, StringComparison.Ordinal);
        }
        finally
        {
            planted.Kill();
        }
    }

    /// <summary>What a writing run does in the sandbox: its own folder, git, a build and a run of what it built.</summary>
    [MacOsFact]
    public async Task A_build_in_the_workspace_still_works()
    {
        Project(package: null);

        var result = await Inside(false, "/bin/sh", "-c",
            "git init -q . && git add -A && git -c user.name=probe -c user.email=probe@example.invalid commit -qm probe && "
            + "dotnet build -nodeReuse:false -p:UseSharedCompilation=false -m:1 -o out && dotnet out/app.dll && git status --short | head -n 1");

        Assert.True(result.ExitCode == 0, result.OutputTail);
        Assert.Contains("built-and-ran", result.OutputTail, StringComparison.Ordinal);
    }

    /// <summary>With the network allowed, a package restore reaches the registry and checks its certificate.</summary>
    [MacOsFact]
    public async Task A_restore_with_the_network_still_works()
    {
        Project(package: "Newtonsoft.Json");

        var result = await Inside(true, "/bin/sh", "-c",
            "curl -sSfo /dev/null https://api.nuget.org/v3/index.json && dotnet restore -p:UseSharedCompilation=false");

        Assert.True(result.ExitCode == 0, result.OutputTail);
    }

    private void Project(string? package)
    {
        var reference = package is null ? "" : $"<ItemGroup><PackageReference Include=\"{package}\" Version=\"13.0.3\" /></ItemGroup>";
        File.WriteAllText(Path.Combine(_work, "app.csproj"),
            $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup>{reference}</Project>");
        File.WriteAllText(Path.Combine(_work, "Program.cs"), "System.Console.WriteLine(\"built-and-ran\");");
    }

    private Task<SandboxResult> Inside(bool network, params string[] argv) => new SeatbeltSandbox(_home).RunAsync(Spec(network, argv, []), default);

    private Task<SandboxResult> InsideAtHome(params string[] argv) =>
        new SeatbeltSandbox(_home).RunAsync(Spec(true, argv, [("HOME", _home)]), default);

    private SandboxSpec Spec(bool network, string[] argv, (string Name, string Value)[] extra)
    {
        var env = new Dictionary<string, string> { ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1", ["DOTNET_NOLOGO"] = "1", ["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0" };
        foreach (var (name, value) in extra)
            env[name] = value;
        return new SandboxSpec(argv, _work, TimeSpan.FromMinutes(5), network, ["DOTNET_ROOT"], env);
    }

    private Task<SandboxResult> Outside(params string[] argv) => new NoSandbox().RunAsync(
        new SandboxSpec(argv, _work, TimeSpan.FromSeconds(60), true, []), default);

    private Task<SandboxResult> OutsideAtHome(params string[] argv) => new NoSandbox().RunAsync(
        new SandboxSpec(argv, _work, TimeSpan.FromSeconds(60), true, [], new Dictionary<string, string> { ["HOME"] = _home }), default);

    private static Process Start(string[] argv, params (string Name, string Value)[] env)
    {
        var info = new ProcessStartInfo(argv[0]) { RedirectStandardOutput = true };
        foreach (var a in argv.Skip(1))
            info.ArgumentList.Add(a);
        foreach (var (name, value) in env)
            info.Environment[name] = value;
        return Process.Start(info)!;
    }

    private async Task<string> Helper()
    {
        var source = Path.Combine(_work, "helper.c");
        var binary = Path.Combine(_work, "helper");
        File.WriteAllText(source, HelperSource);
        var built = await Outside("/usr/bin/cc", "-o", binary, source);
        Assert.True(built.ExitCode == 0, built.OutputTail);
        return binary;
    }

    /// <summary>A minimal application bundle, built in the workspace, whose program creates <paramref name="marker"/>.</summary>
    private string App(string name, string marker)
    {
        var app = Path.Combine(_work, _id + name + ".app");
        var binary = Directory.CreateDirectory(Path.Combine(app, "Contents", "MacOS")).FullName;
        var script = Path.Combine(binary, "run");
        File.WriteAllText(script, $"#!/bin/sh\n/usr/bin/touch '{marker}'\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(Path.Combine(app, "Contents", "Info.plist"),
            $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><plist version=\"1.0\"><dict><key>CFBundleExecutable</key><string>run</string>"
            + $"<key>CFBundleIdentifier</key><string>invalid.{_id}.{name}</string><key>CFBundlePackageType</key><string>APPL</string><key>LSUIElement</key><true/></dict></plist>");
        return app;
    }

    /// <summary>Whether the file turns up within ten seconds.</summary>
    private async Task<bool> Appears(string path) =>
        (await Outside("/bin/sh", "-c", $"for i in $(/usr/bin/seq 50); do [ -e '{path}' ] && exit 0; /bin/sleep 0.2; done; exit 1")).ExitCode == 0;
}
