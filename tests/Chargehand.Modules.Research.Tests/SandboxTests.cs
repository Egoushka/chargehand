using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Research.Api;

namespace Chargehand.Modules.Research.Tests;

/// <summary>Goal 0.7 (ADR 0035): the sandbox a writing run's tests execute in.</summary>
public class SandboxTests
{
    private static SandboxSpec Spec(string work, bool network, params string[] argv) => new(argv, work, TimeSpan.FromSeconds(30), network, []);

    [Fact]
    public void Auto_on_a_machine_with_no_sandbox_refuses_with_an_action()
    {
        var e = Assert.Throws<ChargehandException>(() => SandboxSelector.Select(null, _ => false, isMacOs: false, isLinux: true));
        Assert.Equal(ErrorCode.SandboxUnavailable, e.Code);
        Assert.Contains("sandbox.kind", e.Action, StringComparison.Ordinal);
    }

    [Fact]
    public void None_is_chosen_only_when_asked_for_and_the_platform_sandbox_otherwise()
    {
        Assert.Equal("none", SandboxSelector.Select(new SandboxSettings("none"), _ => false, false, true).Kind);
        Assert.Equal("bubblewrap", SandboxSelector.Select(null, n => n == "bwrap", false, true).Kind);
        Assert.Equal("seatbelt", SandboxSelector.Select(null, n => n == "sandbox-exec", true, false).Kind);
    }

    [Fact]
    public void A_named_sandbox_that_is_missing_is_refused_and_an_unknown_kind_is_invalid()
    {
        Assert.Equal(ErrorCode.SandboxUnavailable, Assert.Throws<ChargehandException>(() => SandboxSelector.Select(new SandboxSettings("bubblewrap"), _ => false, false, true)).Code);
        Assert.Equal(ErrorCode.InvalidRequest, Assert.Throws<ChargehandException>(() => SandboxSelector.Select(new SandboxSettings("docker"), _ => true, true, true)).Code);
    }

    [Fact]
    public void Seatbelt_profile_denies_network_and_credentials_and_writes_only_the_workspace()
    {
        var p = SeatbeltSandbox.Profile(Spec("/w/run", false, "true"), "/h", "/t");
        Assert.Contains("(deny default)", p, StringComparison.Ordinal);
        Assert.DoesNotContain("(allow network", p, StringComparison.Ordinal);
        Assert.Contains("(deny file-read* (subpath \"/h/.ssh\"))", p, StringComparison.Ordinal);
        Assert.Contains("(allow file-write* (subpath \"/w/run\") (subpath \"/t\")", p, StringComparison.Ordinal);
        Assert.Contains("(allow network*)", SeatbeltSandbox.Profile(Spec("/w/run", true, "true"), "/h", "/t"), StringComparison.Ordinal);
    }

    [Fact]
    public void Seatbelt_profile_allows_kernel_names_and_services_one_by_one()
    {
        var off = SeatbeltSandbox.Profile(Spec("/w", false, "true"), "/h", "/t");
        var on = SeatbeltSandbox.Profile(Spec("/w", true, "true"), "/h", "/t");

        Assert.DoesNotContain("(allow sysctl-read)", on, StringComparison.Ordinal);
        Assert.DoesNotContain("(allow mach-lookup)", on, StringComparison.Ordinal);
        Assert.Contains("(deny process-info*)", off, StringComparison.Ordinal);
        Assert.DoesNotContain("com.apple.trustd", off, StringComparison.Ordinal);
        Assert.DoesNotContain("com.apple.SecurityServer", on, StringComparison.Ordinal);
        Assert.Contains("(global-name \"com.apple.trustd.agent\")", on, StringComparison.Ordinal);
    }

    [Fact]
    public void Seatbelt_sets_the_tls_switch_for_networked_runs_only()
    {
        using var on = new SeatbeltSandbox("/h").Wrap(Spec("/w", true, "true"));
        using var off = new SeatbeltSandbox("/h").Wrap(Spec("/w", false, "true"));

        Assert.Equal("1", on.Environment["DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK"]);
        Assert.False(off.Environment.ContainsKey("DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK"));
    }

    [Fact]
    public void Writable_paths_are_bound_writable_in_bubblewrap_and_allowed_in_seatbelt_and_default_to_none()
    {
        var env = new Dictionary<string, string> { ["PATH"] = "/usr/bin" };
        var spec = Spec("/w", false, "true") with { WritablePaths = ["/store", "/cache"] };
        var args = BubblewrapSandbox.Args(spec, [], "/t", env);
        Assert.Equal(["--bind", "/store", "/store"], Triple(args, "/store"));
        Assert.Equal(["--bind", "/cache", "/cache"], Triple(args, "/cache"));
        Assert.DoesNotContain("/store", BubblewrapSandbox.Args(Spec("/w", false, "true"), [], "/t", env));
        var profile = SeatbeltSandbox.Profile(spec, "/h", "/t");
        Assert.Contains("(subpath \"/store\")", profile, StringComparison.Ordinal);
        Assert.Contains("(subpath \"/cache\")", profile, StringComparison.Ordinal);
        Assert.DoesNotContain("/store", SeatbeltSandbox.Profile(Spec("/w", false, "true"), "/h", "/t"), StringComparison.Ordinal);
    }

    private static List<string> Triple(List<string> args, string path)
    {
        var i = args.IndexOf(path);
        return args.GetRange(i - 1, 3);
    }

    [Fact]
    public void Bubblewrap_shares_the_network_only_on_request_and_hides_credentials()
    {
        var env = new Dictionary<string, string> { ["PATH"] = "/usr/bin" };
        using var home = new TempDir();
        var ssh = Directory.CreateDirectory(Path.Combine(home.Path, ".ssh")).FullName;
        var off = BubblewrapSandbox.Args(Spec("/w", false, "true"), [ssh], "/t", env);
        var on = BubblewrapSandbox.Args(Spec("/w", true, "true"), [ssh], "/t", env);
        Assert.DoesNotContain("--share-net", off);
        Assert.Contains("--share-net", on);
        Assert.Contains("--clearenv", off);
        Assert.Equal(["--tmpfs", ssh], off.SkipWhile(a => a != "--tmpfs").Take(2));
        Assert.Equal(["--", "true"], off.TakeLast(2));
    }

    [Fact]
    public void The_environment_is_the_allowlist_plus_named_variables()
    {
        Environment.SetEnvironmentVariable("CHARGEHAND_TEST_PASS", "yes");
        Environment.SetEnvironmentVariable("CHARGEHAND_TEST_SECRET", "no");
        var env = ProcessRunner.Environment("/t", ["CHARGEHAND_TEST_PASS"]);
        Assert.Equal("yes", env["CHARGEHAND_TEST_PASS"]);
        Assert.False(env.ContainsKey("CHARGEHAND_TEST_SECRET"));
        Assert.Equal("/t", env["HOME"]);
    }

    [Fact]
    public async Task No_sandbox_runs_the_command_with_a_cut_environment()
    {
        Environment.SetEnvironmentVariable("CHARGEHAND_TEST_SECRET", "no");
        using var work = new TempDir();
        var r = await new NoSandbox().RunAsync(Spec(work.Path, false, "/bin/sh", "-c", "echo secret=${CHARGEHAND_TEST_SECRET-unset}"), default);
        Assert.Equal(0, r.ExitCode);
        Assert.Contains("secret=unset", r.OutputTail, StringComparison.Ordinal);
    }

    [MacOsFact]
    public async Task Seatbelt_blocks_a_write_outside_the_workspace_and_a_read_of_a_credential_directory()
    {
        using var dir = new TempDir();
        var home = Directory.CreateDirectory(Path.Combine(dir.Path, "home")).FullName;
        Directory.CreateDirectory(Path.Combine(home, ".ssh"));
        File.WriteAllText(Path.Combine(home, ".ssh", "id"), "topsecret");
        var work = Directory.CreateDirectory(Path.Combine(dir.Path, "work")).FullName;
        var outside = Path.Combine(dir.Path, "outside.txt");
        var sandbox = new SeatbeltSandbox(home);

        var write = await sandbox.RunAsync(Spec(work, false, "/bin/sh", "-c", $"echo x > '{outside}'"), default);
        var read = await sandbox.RunAsync(Spec(work, false, "/bin/cat", Path.Combine(home, ".ssh", "id")), default);
        var inside = await sandbox.RunAsync(Spec(work, false, "/bin/sh", "-c", "echo ok > inside.txt && cat inside.txt"), default);

        Assert.NotEqual(0, write.ExitCode);
        Assert.False(File.Exists(outside));
        Assert.NotEqual(0, read.ExitCode);
        Assert.DoesNotContain("topsecret", read.OutputTail, StringComparison.Ordinal);
        Assert.Equal(0, inside.ExitCode);
        Assert.Contains("ok", inside.OutputTail, StringComparison.Ordinal);
    }

    [BubblewrapFact]
    public async Task Bubblewrap_blocks_a_write_outside_the_workspace_and_hides_a_credential_directory()
    {
        using var dir = new TempDir();
        var home = Directory.CreateDirectory(Path.Combine(dir.Path, "home")).FullName;
        Directory.CreateDirectory(Path.Combine(home, ".ssh"));
        File.WriteAllText(Path.Combine(home, ".ssh", "id"), "topsecret");
        var work = Directory.CreateDirectory(Path.Combine(dir.Path, "work")).FullName;
        var outside = Path.Combine(dir.Path, "outside.txt");
        var sandbox = new BubblewrapSandbox(home);

        var write = await sandbox.RunAsync(Spec(work, false, "/bin/sh", "-c", $"echo x > '{outside}'"), default);
        var read = await sandbox.RunAsync(Spec(work, false, "/bin/cat", Path.Combine(home, ".ssh", "id")), default);
        var inside = await sandbox.RunAsync(Spec(work, false, "/bin/sh", "-c", "echo ok > inside.txt && cat inside.txt"), default);

        Assert.NotEqual(0, write.ExitCode);
        Assert.False(File.Exists(outside));
        Assert.NotEqual(0, read.ExitCode);
        Assert.DoesNotContain("topsecret", read.OutputTail, StringComparison.Ordinal);
        Assert.Equal(0, inside.ExitCode);
        Assert.Contains("ok", inside.OutputTail, StringComparison.Ordinal);
    }

    [MacOsFact]
    public async Task Seatbelt_blocks_a_connection_unless_the_network_is_allowed()
    {
        using var dir = new TempDir();
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var connect = new[] { "/usr/bin/nc", "-z", "-w", "2", "127.0.0.1", port };
            Assert.NotEqual(0, (await new SeatbeltSandbox().RunAsync(Spec(dir.Path, false, connect), default)).ExitCode);
            Assert.Equal(0, (await new SeatbeltSandbox().RunAsync(Spec(dir.Path, true, connect), default)).ExitCode);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void A_wrapped_command_is_the_argv_with_the_cut_environment_the_callers_values_and_a_private_home()
    {
        using var work = new TempDir();
        var launch = new NoSandbox().Wrap(Spec(work.Path, false, "agent", "--acp") with { Env = new Dictionary<string, string> { ["AGENT_KEY"] = "k" } });
        var home = launch.Environment["HOME"];

        Assert.Equal("agent", launch.FileName);
        Assert.Equal(["--acp"], launch.Arguments);
        Assert.Equal("k", launch.Environment["AGENT_KEY"]);
        Assert.Equal(home, launch.Environment["TMPDIR"]);
        Assert.Equal(work.Path, launch.WorkingDirectory);
        Assert.True(Directory.Exists(home));
        launch.Dispose();
        Assert.False(Directory.Exists(home));
    }

    [Fact]
    public void A_value_the_caller_sets_does_not_widen_the_allowlist_for_anything_else()
    {
        Environment.SetEnvironmentVariable("CHARGEHAND_TEST_SECRET", "no");
        using var work = new TempDir();
        using var launch = new NoSandbox().Wrap(Spec(work.Path, false, "agent") with { Env = new Dictionary<string, string> { ["AGENT_KEY"] = "k" } });

        Assert.DoesNotContain("CHARGEHAND_TEST_SECRET", launch.Environment.Keys);
    }

    [Fact]
    public async Task A_timed_out_run_returns_even_when_an_escaped_grandchild_holds_its_output_open()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var work = new TempDir();
        var env = new Dictionary<string, string> { ["PATH"] = Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin" };
        var started = System.Diagnostics.Stopwatch.StartNew();

        var result = await ProcessRunner.RunAsync("/bin/sh", ["-c", "(sleep 30 &) ; sleep 30"], env, work.Path, TimeSpan.FromSeconds(1), default);

        Assert.True(result.TimedOut);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(20), $"took {started.Elapsed}");
    }

    [MacOsFact]
    public void A_wrapped_seatbelt_command_runs_under_the_generated_profile()
    {
        using var work = new TempDir();
        using var launch = new SeatbeltSandbox().Wrap(Spec(work.Path, true, "agent", "--acp") with { Env = new Dictionary<string, string> { ["AGENT_KEY"] = "k" } });

        Assert.Equal("/usr/bin/sandbox-exec", launch.FileName);
        Assert.Equal(["-p"], launch.Arguments.Take(1));
        Assert.Contains("(allow network*)", launch.Arguments[1], StringComparison.Ordinal);
        Assert.Equal(["--", "agent", "--acp"], launch.Arguments.Skip(2));
        Assert.Equal("k", launch.Environment["AGENT_KEY"]);
    }

    [Fact]
    public void A_wrapped_bubblewrap_command_sets_the_environment_inside_and_runs_the_argv_last()
    {
        using var work = new TempDir();
        using var launch = new BubblewrapSandbox().Wrap(Spec(work.Path, true, "agent", "--acp") with { Env = new Dictionary<string, string> { ["AGENT_KEY"] = "k" } });

        Assert.Equal("bwrap", launch.FileName);
        Assert.Contains("--share-net", launch.Arguments);
        var key = launch.Arguments.ToList().IndexOf("AGENT_KEY");
        Assert.Equal("--setenv", launch.Arguments[key - 1]);
        Assert.Equal("k", launch.Arguments[key + 1]);
        Assert.Equal(["--", "agent", "--acp"], launch.Arguments.TakeLast(3));
    }

    [MacOsFact]
    public async Task A_wrapped_seatbelt_process_reads_the_checkout_but_cannot_write_into_it()
    {
        using var dir = new TempDir();
        var checkout = Directory.CreateDirectory(Path.Combine(dir.Path, "checkout")).FullName;
        File.WriteAllText(Path.Combine(checkout, "a.txt"), "readable");
        var work = Directory.CreateDirectory(Path.Combine(dir.Path, "work")).FullName;
        using var launch = new SeatbeltSandbox().Wrap(Spec(work, false, "/bin/sh", "-c", $"cat '{checkout}/a.txt' && echo x > '{checkout}/b.txt'"));

        var psi = new System.Diagnostics.ProcessStartInfo(launch.FileName) { WorkingDirectory = launch.WorkingDirectory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in launch.Arguments)
            psi.ArgumentList.Add(a);
        psi.Environment.Clear();
        foreach (var (k, v) in launch.Environment)
            psi.Environment[k] = v;
        using var process = System.Diagnostics.Process.Start(psi)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();

        Assert.Contains("readable", output, StringComparison.Ordinal);
        Assert.NotEqual(0, process.ExitCode);
        Assert.False(File.Exists(Path.Combine(checkout, "b.txt")));
    }
}

/// <summary>Runs a test only on macOS, where <c>sandbox-exec</c> exists.</summary>
public sealed class MacOsFactAttribute : FactAttribute
{
    public MacOsFactAttribute()
    {
        if (!OperatingSystem.IsMacOS())
            Skip = "macOS only";
    }
}

/// <summary>Runs a test only on Linux with a working <c>bwrap</c> (user namespaces can be off in a container).</summary>
public sealed class BubblewrapFactAttribute : FactAttribute
{
    public BubblewrapFactAttribute()
    {
        if (!OperatingSystem.IsLinux() || !Works())
            Skip = "needs Linux with a working bwrap";
    }

    private static bool Works()
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("bwrap", ["--ro-bind", "/", "/", "--unshare-all", "--", "/bin/true"])
            { RedirectStandardError = true });
            return p is not null && p.WaitForExit(10_000) && p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
