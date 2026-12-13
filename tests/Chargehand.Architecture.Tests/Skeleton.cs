using System.Xml.Linq;

namespace Chargehand.Architecture.Tests;

/// <summary>The projects of the feature-module skeleton (ADR 0060), found on disk, with their layer.</summary>
internal static class Skeleton
{
    /// <summary>Bottom to top. A project references only projects in a lower layer; a new project needs a row here.</summary>
    public static readonly IReadOnlyDictionary<string, int> Layers = new Dictionary<string, int>
    {
        // The published wire contract (schemas, result/v1): the one project outside the skeleton new code may use.
        ["Chargehand.Contracts"] = 0,
        ["Chargehand.Kernel"] = 1,
        // ADR 0086, decision 7: a client library that references nothing in chargehand (StandaloneLibraryTests). Layer 0: it sits below everything.
        ["AgentClientProtocol.Net"] = 0,
        ["Chargehand.Modules.Ledger"] = 2,
        ["Chargehand.Modules.Memory"] = 2,
        ["Chargehand.Modules.Journal"] = 2,
        // The event log (ADR 0090) and the threads derived from it: on the Kernel only, so any module above may append to it later.
        ["Chargehand.Modules.Events"] = 2,
        // driven.forge: Handover (push, pull request) and Oversight (pull-request outcomes) both read it.
        ["Chargehand.Modules.Forge"] = 2,
        // A public repository's shallow clone (gh:owner/name), separate from anything else here.
        ["Chargehand.Modules.PeerClones"] = 2,
        // The landing service core (ADR 0102): git plumbing and a queue, on the Kernel only.
        ["Chargehand.Modules.Landing"] = 2,
        // Accounts prices a request against the account's spend, which the Ledger keeps.
        ["Chargehand.Modules.Accounts"] = 3,
        // Warms a checkout's restore results when the event log says one was made (ADR 0090): reads and appends events only.
        ["Chargehand.Modules.Warmer"] = 3,
        // Below Sessions, where the governor runs (ADR 0060, amendment of 2026-10-14).
        ["Chargehand.Modules.Oversight"] = 3,
        // The task pool (ADR 0099): below Sessions and Intake, which take work from it; on Contracts and the Kernel only.
        ["Chargehand.Modules.Pool"] = 3,
        // Reads the run log (Ledger), the forge and the learning records (Oversight): a read model with nothing below that reads it.
        ["Chargehand.Modules.Economics"] = 4,
        // Gateway, Runners, Sessions: the container engine checks egress settings with the gateway's rules, and sessions run on the
        // engine (ADR 0060, amendment "Gateway, Runners and Sessions in order").
        ["Chargehand.Modules.Gateway"] = 4,
        // Steerable agent conversations (ADR 0086): scoped by Accounts' principal, priced against the Ledger's spend; the ACP runtime and the hosts sit above.
        ["Chargehand.Modules.Conversations"] = 4,
        ["Chargehand.Modules.Runners"] = 5,
        ["Chargehand.Modules.Sessions"] = 6,
        // Below Tasks, which calls the handover and integrator mid-task.
        ["Chargehand.Modules.Handover"] = 7,
        ["Chargehand.Modules.Tasks"] = 8,
        ["Chargehand.Modules.Batches"] = 9,
        ["Chargehand.Modules.Research"] = 9,
        ["Chargehand.Modules.Intake"] = 10,
        ["Chargehand.Modules.Console"] = 10,
        ["Chargehand.Modules.Evaluation"] = 10,
        ["Chargehand.Modules.Onboarding"] = 10,
        ["Chargehand.Modules.Watch"] = 10,
        // ADR 0086, decision 8. The IWorkerRuntime adapter lives here too: it sits above Research, which owns the interface and the sandbox.
        ["Chargehand.Runtimes.Acp"] = 10,
        ["Chargehand.Runtimes.ClaudeCode"] = 10,
        ["Chargehand.Runtimes.OpenCode"] = 10,
        ["Chargehand.Hosts.Cli"] = 11,
        ["Chargehand.Hosts.Server"] = 11,
        ["Chargehand.Hosts.Runner"] = 11,
        ["Chargehand.Hosts.Session"] = 11,
    };

    /// <summary>Libraries meant to leave this repository: they are not modules, so the module rules on public surface do not apply to them.</summary>
    public static readonly string[] Standalone = ["AgentClientProtocol.Net"];

    public static readonly string[] Folders = ["src/Shared", "src/Modules", "src/Runtimes", "src/Hosts"];

    public static string Root { get; } = FindRoot();

    public static IEnumerable<string> ProjectFiles() =>
        Folders.SelectMany(f => Directory.EnumerateFiles(Path.Combine(Root, f), "*.csproj", SearchOption.AllDirectories));

    public static string Name(string projectFile) => Path.GetFileNameWithoutExtension(projectFile);

    public static IEnumerable<string> References(string projectFile) =>
        XDocument.Load(projectFile).Descendants("ProjectReference")
            .Select(r => Path.GetFileNameWithoutExtension(r.Attribute("Include")!.Value.Replace('\\', '/')));

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Chargehand.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Chargehand.slnx not found above the test output.");
    }
}
