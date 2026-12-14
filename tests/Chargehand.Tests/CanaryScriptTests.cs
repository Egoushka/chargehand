using System.Diagnostics;

namespace Chargehand.Tests;

/// <summary>scripts/canary.sh: a failing health answer is posted to the ntfy topic, directly or through the SOCKS5 proxy, and an alert that no route
/// delivered exits 2 instead of looking like a quiet failure. A fake <c>curl</c> first on PATH stands in for the server and the topic; it needs bash.</summary>
public sealed class CanaryScriptTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private (int Exit, string Output, string Calls) Run(bool directPostWorks, bool socksPostWorks, bool withSocks)
    {
        var calls = Path.Combine(_dir.Path, "calls.log");
        var bin = Directory.CreateDirectory(Path.Combine(_dir.Path, "bin")).FullName;
        var curl = Path.Combine(bin, "curl");
        File.WriteAllText(curl, "#!/bin/bash\n"
            + "echo \"$*\" >> \"$CALLS\"\n"
            + "case \"$*\" in\n"
            + "  *\"/v1/health\"*) printf '{\"status\":\"failing\"}\\n503'; exit 0;;\n"
            + "  *--socks5-hostname*) [ \"$SOCKS_OK\" = 1 ] && exit 0 || exit 7;;\n"
            + "  *) [ \"$DIRECT_OK\" = 1 ] && exit 0 || exit 7;;\n"
            + "esac\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(curl, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var psi = new ProcessStartInfo("bash") { WorkingDirectory = _dir.Path, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add(Repo.Path("scripts", "canary.sh"));
        psi.ArgumentList.Add("local");
        psi.Environment["PATH"] = bin + ":" + Environment.GetEnvironmentVariable("PATH");
        psi.Environment["CALLS"] = calls;
        psi.Environment["CHARGEHAND_URL"] = "http://127.0.0.1:4300";
        psi.Environment["CHARGEHAND_API_KEY"] = "not-a-key";
        psi.Environment["CHARGEHAND_CANARY_NTFY"] = "http://topic.example/alerts";
        if (withSocks)
            psi.Environment["CHARGEHAND_CANARY_NTFY_SOCKS"] = "127.0.0.1:1055";
        psi.Environment["DIRECT_OK"] = directPostWorks ? "1" : "0";
        psi.Environment["SOCKS_OK"] = socksPostWorks ? "1" : "0";
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output, File.Exists(calls) ? File.ReadAllText(calls) : "");
    }

    [Fact]
    public void A_failing_server_is_posted_to_the_topic_and_exits_1()
    {
        var (exit, output, calls) = Run(directPostWorks: true, socksPostWorks: false, withSocks: true);

        Assert.Equal(1, exit);
        Assert.Contains("alert delivered", output);
        Assert.Contains("http://topic.example/alerts", calls);
        Assert.DoesNotContain("--socks5-hostname", calls);
    }

    [Fact]
    public void A_topic_the_direct_route_cannot_reach_is_tried_through_the_proxy()
    {
        var (exit, output, calls) = Run(directPostWorks: false, socksPostWorks: true, withSocks: true);

        Assert.Equal(1, exit);
        Assert.Contains("alert delivered", output);
        Assert.Contains("--socks5-hostname 127.0.0.1:1055", calls);
    }

    [Fact]
    public void An_alert_no_route_delivered_exits_2_and_says_so()
    {
        var (exit, output, _) = Run(directPostWorks: false, socksPostWorks: false, withSocks: true);

        Assert.Equal(2, exit);
        Assert.Contains("NOT delivered", output);
    }

    [Fact]
    public void Without_a_proxy_a_refused_post_exits_2()
    {
        var (exit, output, calls) = Run(directPostWorks: false, socksPostWorks: true, withSocks: false);

        Assert.Equal(2, exit);
        Assert.Contains("NOT delivered", output);
        Assert.DoesNotContain("--socks5-hostname", calls);
    }
}
