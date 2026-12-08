using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Chargehand.Modules.Sessions.Api;

/// <summary>Refuses a session whose Codex binary is not the version the profile pinned (ADR 0109): the <c>codex exec --json</c> stream is not a stable contract, so a session
/// never runs on a build the parser was not checked against. Claude Code is not pinned and not probed.</summary>
public sealed partial class AgentVersion
{
    /// <summary>The variable the profile's pinned Codex version reaches the session container in; absent or empty: no check.</summary>
    public const string CodexVariable = "CHARGEHAND_CODEX_VERSION";

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    private readonly Func<CancellationToken, Task<string>> _probe;

    /// <param name="probe">Returns the output of <c>&lt;binary&gt; --version</c> (for Codex <c>codex-cli 0.x.y</c>); a test passes a fake.</param>
    public AgentVersion(Func<CancellationToken, Task<string>> probe) => _probe = probe;

    /// <summary>The probe that runs <c>&lt;binary&gt; --version</c>.</summary>
    public static AgentVersion Running(string binary) => new(ct => RunAsync(binary, ct));

    /// <summary>The version number in a <c>--version</c> output or a pinned value (<c>codex-cli 0.46.0</c>, <c>0.46.0</c>, <c>0.47.0-alpha.1</c>); null when there is none.</summary>
    public static string? Parse(string? text) => text is not null && Number().Match(text) is { Success: true } m ? m.Value : null;

    /// <summary>Why the session may not start, or null when it may: the agent is not Codex, nothing is pinned, or the binary reports the pinned version.</summary>
    /// <param name="expected">The pinned version (<see cref="CodexVariable"/>); null or empty: not checked.</param>
    public async Task<string?> RefusalAsync(ISessionAgent agent, string? expected, CancellationToken ct)
    {
        if (agent is not CodexAgent || string.IsNullOrWhiteSpace(expected))
            return null;
        var wanted = Parse(expected);
        if (wanted is null)
            return $"{CodexVariable} '{expected.Trim()}' is not a version number";
        string output;
        try
        {
            output = await _probe(ct);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return $"could not run '{agent.Binary} --version': {e.Message}";
        }
        var found = Parse(output);
        if (found is null)
            return $"could not read a version from '{agent.Binary} --version' (got '{Shorten(output)}'); the profile pins {wanted}";
        return found == wanted ? null : $"{agent.Binary} is version {found} but the profile pins {wanted}; rebuild the session image with the pinned version";
    }

    private static string Shorten(string text)
    {
        var line = text.Trim().ReplaceLineEndings(" ");
        return line.Length <= 80 ? line : line[..80];
    }

    private static async Task<string> RunAsync(string binary, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(binary, ["--version"]) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("could not start " + binary);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ProbeTimeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException("timed out");
        }
        return await output + "\n" + await error;
    }

    [GeneratedRegex(@"\d+\.\d+\.\d+(?:-[0-9A-Za-z][0-9A-Za-z.\-]*)?", RegexOptions.CultureInvariant)]
    private static partial Regex Number();
}
