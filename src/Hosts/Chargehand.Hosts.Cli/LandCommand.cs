using System.Diagnostics;
using Chargehand.Modules.Landing.Api;

namespace Chargehand.Hosts.Cli;

/// <summary><c>chargehand land</c> (ADR 0102): <c>serve --root DIR [--socket PATH] [--terms FILE]</c> runs the landing service on a unix socket,
/// <c>init OWNER/NAME --root DIR [--remote URL] [--branch B]</c> creates a repository's store, <c>report ID --root DIR</c> prints a landing's record.
/// The saved copy is pushed with git's own credential (the environment the service was started in); a value of GH_TOKEN is also a literal the scan refuses.</summary>
internal static class LandCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var verb = args.FirstOrDefault() ?? "";
        var rest = args.Skip(1).ToArray();
        var root = Option(rest, "--root");
        if (root is null)
        {
            Console.Error.WriteLine("land: --root DIR is required");
            return 2;
        }
        return verb switch
        {
            "serve" => await ServeAsync(root, Option(rest, "--socket") ?? Path.Combine(root, "land.sock"), Option(rest, "--terms")),
            "init" => await InitAsync(root, rest),
            "report" => Report(root, rest.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal) && a != root) ?? ""),
            _ => Usage(),
        };
    }

    private static async Task<int> ServeAsync(string root, string socket, string? termsFile)
    {
        var literals = new[] { Environment.GetEnvironmentVariable("GH_TOKEN"), Environment.GetEnvironmentVariable("GITHUB_TOKEN") }.Where(v => !string.IsNullOrEmpty(v)).Select(v => v!).ToList();
        var terms = termsFile is not null && File.Exists(termsFile) ? File.ReadAllLines(termsFile).Where(l => l.Trim().Length > 0 && !l.StartsWith('#')).ToList() : [];
        var runner = new ProcessCheckRunner { OutputDir = Path.Combine(root, "outputs") };
        var options = new LandingOptions(root, Literals: literals, Terms: terms,
            ProofStore: Environment.GetEnvironmentVariable("TCACHE_STORE"),
            ProofProver: Environment.GetEnvironmentVariable("TCACHE_PROVER"))
        {
            Statuses = new GhCommitStatuses(),
            CheckAhead = 3,     // a starting value: `ws land flow` shows how long a queue still waits
        };
        var service = new LandingService(options, new GitMirror(), runner, new WhBoardReporter(), boardPoster: new WhBoardPoster());
        runner.SilenceLimit = service.SlowestLanding;
        var back = service.Recover();
        if (back > 0)
            Console.WriteLine($"land: put back {back} landing(s) that had no verdict when the last server ended");
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        Console.WriteLine($"land: serving {socket} (root {root})");
        using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, ctx =>
        {
            ctx.Cancel = true;
            stop.Cancel();
        });
        await new LandingSocketServer(service, socket).RunAsync(stop.Token);
        await service.StopAsync();   // a check's process group never outlives the service: it would hold the lock and the socket
        return 0;
    }

    private static async Task<int> InitAsync(string root, string[] rest)
    {
        var repo = rest.FirstOrDefault(a => a.Contains('/', StringComparison.Ordinal) && !a.StartsWith('-') && a != root);
        if (repo is null)
        {
            Console.Error.WriteLine("land init: OWNER/NAME is required");
            return 2;
        }
        var service = new LandingService(new LandingOptions(root), new GitMirror(), new ProcessCheckRunner());
        await service.InitRepoAsync(repo, Option(rest, "--remote") ?? $"https://github.com/{repo}.git", Option(rest, "--branch") ?? "main");
        Console.WriteLine($"land: {repo} ready at {service.DirOf(repo)}");
        return 0;
    }

    private static int Report(string root, string id)
    {
        var text = new LandingLedger(Path.Combine(root, "ledger.jsonl")).Report(id);
        Console.WriteLine(text ?? "no verdict yet");
        return text is null ? 1 : 0;
    }

    private static int Usage()
    {
        Console.Error.WriteLine("usage: chargehand land serve|init|report --root DIR ...");
        return 2;
    }

    private static string? Option(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

/// <summary>Files one board item per red test set through <c>wh board add</c>; the service has already checked it was not filed before.</summary>
internal sealed class WhBoardReporter : IBaselineReporter
{
    public async Task FileAsync(string repo, string check, IReadOnlyList<string> failed, string mainCommit, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("wh") { RedirectStandardOutput = true, RedirectStandardError = true };
        string[] args =
        [
            "board", "add", "--kind", "task", "--title", $"{repo}: {check} is red on main ({failed[0]}{(failed.Count > 1 ? $" and {failed.Count - 1} more" : "")})",
            "--how", $"Fix or quarantine: {string.Join(", ", failed)} fail on {mainCommit[..Math.Min(10, mainCommit.Length)]} of {repo}. Landings exclude them until fixed. Done when {check} passes on main.",
            "--priority", "normal",
        ];
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start wh");
        var err = p.StandardError.ReadToEndAsync(ct);
        await p.StandardOutput.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        if (p.ExitCode != 0)
            throw new InvalidOperationException("wh board add failed: " + (await err).Trim());
    }
}

internal sealed class WhBoardPoster : ILandingBoardPoster
{
    public async Task PostAsync(string itemId, string text, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("wh") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "board", "post", itemId, text })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start wh");
        var err = p.StandardError.ReadToEndAsync(ct);
        await p.StandardOutput.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        if (p.ExitCode != 0)
            throw new InvalidOperationException("wh board post failed: " + (await err).Trim());
    }
}
