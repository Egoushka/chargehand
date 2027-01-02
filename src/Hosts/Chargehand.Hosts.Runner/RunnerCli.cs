using System.Net;
using Chargehand.Kernel;
using Chargehand.Modules.Runners.Api;

namespace Chargehand.Hosts.Runner;

/// <summary><c>chargehand runner --listen &lt;ip:port&gt; --images &lt;digest,...&gt; --egress-image &lt;digest&gt; [--max-containers N] [--allowed-hosts a,b]</c>:
/// the runner service in front of the container engine (ADR 0039). <c>--fallback-host</c> is the one host a model endpoint's fallback key may go to (ADR 0088; none: no fallback). <c>--max-bundle-mb</c> is the most a repository bundle the server sends may be (ADR 0058; default 512). <c>--codex-homes</c> lists the host directories holding a <c>codex login</c> a start may mount as its Codex home (ADR 0109; none: no start may). <c>--cgroup-slice</c> is the walled slice every container runs under (<see cref="WalledSlice"/>; default sessionload-runs.slice). <c>--cgroup-root</c> is where the host's cgroup tree is (default /sys/fs/cgroup; a runner in a container mounts it read-only): the slice's free memory and each session's peak are read there. Profile-free; the bearer key is the environment variable
/// <c>CHARGEHAND_RUNNER_KEY</c>, never an argument, so it does not show in a process listing.</summary>
public static class RunnerCli
{
    public const string KeyVariable = "CHARGEHAND_RUNNER_KEY";

    public const string Usage = "usage: chargehand runner --listen <ip:port> --images <name@sha256:...,...> --egress-image <name@sha256:...> [--max-containers N] [--allowed-hosts a,b] [--source-roots /dir,...] [--outside-networks name,...] [--forwards listen=host:port,...] [--service-images name@sha256:...,...] [--max-bundle-mb N] [--fallback-host host] [--keep-awake on|off] [--drain-on battery,lid] [--drain-file /path] [--host-source auto|proc|engine] [--codex-homes /dir,...] [--cgroup-slice name.slice] [--cgroup-root /dir]  (key: CHARGEHAND_RUNNER_KEY)";

    public static RunnerSettings? Parse(IReadOnlyList<string> args, string? key, TextWriter error)
    {
        if (string.IsNullOrEmpty(key))
            return Fail(error, $"{KeyVariable} is not set: the runner needs a bearer key in that environment variable.");
        var options = new Options();
        for (var i = 0; i < args.Count; i += 2)
        {
            if (i + 1 >= args.Count)
                return Fail(error, $"{args[i]} needs a value");
            var flag = args[i];
            var value = args[i + 1];
            if (!Apply(options, flag, value))
                return Fail(error, KnownOptions.Contains(flag) ? $"{flag} has an invalid value '{value}'" : $"unknown argument '{flag}'");
        }
        if (Invalid(options) is { } reason)
            return Fail(error, reason);
        var drain = DrainRules.ParseOn(options.DrainOn, options.DrainFile)!;
        Warn(options, drain, error);
        return new RunnerSettings(options.Listen!.Port, key, new RunnerPolicy(options.Images!, options.Egress!, options.Max, SourceRoots: options.Roots, OutsideNetworks: options.Outside, Forwards: options.Forwards, ServiceImages: options.ServiceImages, MaxBundleBytes: options.MaxBundleMb * 1024L * 1024, FallbackHost: options.FallbackHost, CodexHomes: options.CodexHomes), options.Listen.Address.ToString(), options.Hosts,
            new RunnerOptions(options.KeepAwake, drain.Any ? drain : null, options.HostSource), options.Slice, options.CgroupRoot);
    }

    public static async Task<int> RunAsync(IReadOnlyList<string> args, TextWriter error, CancellationToken ct)
    {
        if (Parse(args, Environment.GetEnvironmentVariable(KeyVariable), error) is not { } settings)
            return 2;
        var engine = new DockerCliEngine(cgroupRoot: settings.CgroupRoot, slice: settings.CgroupSlice);
        await ClearLeftoversAsync(engine, error, ct);
        var options = settings.Options ?? new RunnerOptions();
        // The runner's own /proc, unless it is on a machine whose engine is a virtual machine: then the engine is asked (ADR 0058).
        IHostSource host = options.HostSource == "engine" || (options.HostSource == "auto" && !OperatingSystem.IsLinux()) ? new EngineHostProbe(engine, settings.Policy.Images[0]) : new HostProbe(sliceFreeMb: () => SliceRoom.FreeMb(settings.CgroupRoot, settings.CgroupSlice));
        if (options.Drain is { } rules)
            host = new DrainingHost(host, new HostDrain(rules, new MacPowerReader()));
        var app = RunnerServer.Create(settings, engine, host);
        await app.StartAsync(ct);
        error.WriteLine($"runner listening on {string.Join(", ", app.Urls)}");
        using var holder = new CaffeinateHolder();
        var awake = options.KeepAwake && OperatingSystem.IsMacOS() ? Task.Run(() => new KeepAwake(engine.RunningSessionsAsync, holder, log: message => error.WriteLine(message)).RunAsync(ct), CancellationToken.None) : Task.CompletedTask;
        try
        {
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (OperationCanceledException)
        {
            // agent-checks: allow empty-catch -- the runner stops when the caller cancels.
        }
        await awake;
        await app.StopAsync(CancellationToken.None);
        return 0;
    }

    /// <summary>A runner that was killed mid-transfer or mid-workspace leaves a helper container created and never started; the engine would keep it. An engine that does not answer now is a note: the first transfer of
    /// the run clears its own helper anyway.</summary>
    internal static async Task ClearLeftoversAsync(DockerCliEngine engine, TextWriter error, CancellationToken ct)
    {
        try
        {
            var removed = await engine.RemoveStaleHelpersAsync(ct);
            if (removed.Count > 0)
                error.WriteLine($"removed {removed.Count} leftover helper containers: {string.Join(", ", removed)}");
        }
        catch (ChargehandException e)
        {
            error.WriteLine($"note: leftover helper containers were not cleared ({e.Message})");
        }
    }

    private static readonly HashSet<string> KnownOptions = ["--listen", "--images", "--egress-image", "--max-containers", "--outside-networks", "--forwards", "--source-roots", "--allowed-hosts", "--service-images", "--max-bundle-mb", "--fallback-host", "--keep-awake", "--drain-on", "--drain-file", "--host-source", "--codex-homes", "--cgroup-slice", "--cgroup-root"];

    private static bool Apply(Options o, string flag, string value) =>
        ApplyBasic(o, flag, value) || ApplyLists(o, flag, value) || ApplyMachine(o, flag, value) || ApplyRuntime(o, flag, value);

    private static bool ApplyBasic(Options o, string flag, string value)
    {
        switch (flag)
        {
            case "--listen" when IPEndPoint.TryParse(value, out var endpoint):
                o.Listen = endpoint;
                return true;
            case "--images":
                o.Images = Split(value);
                return true;
            case "--egress-image":
                o.Egress = value;
                return true;
            case "--max-containers" when int.TryParse(value, out var n) && n is >= 1 and <= 64:
                o.Max = n;
                return true;
            case "--max-bundle-mb" when int.TryParse(value, out var mb) && mb is >= 1 and <= 4096:
                o.MaxBundleMb = mb;
                return true;
            default:
                return false;
        }
    }

    private static bool ApplyLists(Options o, string flag, string value)
    {
        switch (flag)
        {
            case "--outside-networks":
                o.Outside = Split(value);
                return true;
            case "--forwards":
                o.Forwards = Split(value);
                return true;
            case "--source-roots":
                o.Roots = Split(value);
                return true;
            case "--allowed-hosts":
                o.Hosts = Split(value);
                return true;
            case "--codex-homes":
                o.CodexHomes = Split(value);
                return true;
            case "--service-images":
                o.ServiceImages = Split(value);
                return true;
            default:
                return false;
        }
    }

    private static bool ApplyMachine(Options o, string flag, string value)
    {
        switch (flag)
        {
            case "--fallback-host" when IsFallbackHost(value):
                o.FallbackHost = value.Trim().TrimEnd('.').ToLowerInvariant();
                return true;
            case "--keep-awake" when value is "on" or "off":
                o.KeepAwake = value == "on";
                return true;
            case "--drain-on" when DrainRules.ParseOn(value, null) is not null:
                o.DrainOn = value;
                return true;
            case "--drain-file" when IsAbsolutePathWithoutParent(value):
                o.DrainFile = value;
                return true;
            default:
                return false;
        }
    }

    private static bool ApplyRuntime(Options o, string flag, string value)
    {
        switch (flag)
        {
            case "--host-source" when value is "auto" or "proc" or "engine":
                o.HostSource = value;
                return true;
            case "--cgroup-slice" when WalledSlice.Known.Contains(value, StringComparer.Ordinal):
                o.Slice = value;
                return true;
            case "--cgroup-root" when IsAbsolutePathWithoutParent(value):
                o.CgroupRoot = value;
                return true;
            default:
                return false;
        }
    }

    private static List<string> Split(string value) =>
        [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static bool IsFallbackHost(string value) =>
        value.IndexOfAny(['/', '?', '#', '@', ':']) < 0
        && (Chargehand.Modules.Gateway.Api.FallbackEndpoint.Parse($"https://{value}", out _) is not null
            || Chargehand.Modules.Gateway.Api.FallbackEndpoint.Parse($"http://{value}", out _) is not null);

    private static bool IsAbsolutePathWithoutParent(string value) =>
        value.StartsWith('/') && !value.Contains("..", StringComparison.Ordinal);

    private static string? Invalid(Options o) => BasicProblem(o) ?? ListProblem(o);

    private static string? BasicProblem(Options o)
    {
        if (o.Listen is null)
            return "--listen is required (ip:port)";
        if (o.Images is not { Count: > 0 })
            return "--images is required (name@sha256:<digest>, comma separated)";
        if (o.Images.FirstOrDefault(i => !ContainerTemplate.IsImageReference(i)) is { } badImage)
            return $"--images: '{badImage}' is not name@sha256:<64 hex> (a tag is not accepted)";
        if (o.Egress is null)
            return "--egress-image is required (name@sha256:<digest>)";
        if (!ContainerTemplate.IsImageReference(o.Egress))
            return $"--egress-image: '{o.Egress}' is not name@sha256:<64 hex> (a tag is not accepted)";
        return null;
    }

    private static string? ListProblem(Options o)
    {
        if (o.Roots.FirstOrDefault(r => !r.StartsWith('/') || r.TrimEnd('/').Length == 0 || r.Contains("..", StringComparison.Ordinal)) is { } badRoot)
            return $"--source-roots: '{badRoot}' must be an absolute path without '..'";
        if (o.CodexHomes.FirstOrDefault(h => !ContainerTemplate.IsCodexHomePath(h)) is { } badHome)
            return $"--codex-homes: '{badHome}' must be a plain absolute directory (no '..', colon, comma or whitespace)";
        if (o.ServiceImages.FirstOrDefault(i => !ContainerTemplate.IsImageReference(i)) is { } badService)
            return $"--service-images: '{badService}' is not name@sha256:<64 hex> (a tag is not accepted)";
        if (o.Forwards.FirstOrDefault(f => Chargehand.Modules.Gateway.Api.PortForward.Parse(f) is null) is { } badForward)
            return $"--forwards: '{badForward}' is not listen-port=host:port";
        return null;
    }

    private static void Warn(Options o, DrainRules drain, TextWriter error)
    {
        // Each of these starts fine and then silently refuses work: say so now.
        if (o.Roots.Count == 0)
            error.WriteLine("note: no --source-roots, so the runner prepares no workspace from a path (a server that sends the repository as a bundle needs none)");
        if (o.Outside.Count == 0)
            error.WriteLine("note: no --outside-networks, so an egress container can join no network but the default one");
        if (o.Forwards.Count == 0)
            error.WriteLine("note: no --forwards, so an egress container carries no forward and a session cannot call the server back");
        if (o.KeepAwake && !OperatingSystem.IsMacOS())
            error.WriteLine("note: --keep-awake does nothing here: it holds a Mac awake with caffeinate");
        if ((drain.OnBattery || drain.OnLidClosed) && !OperatingSystem.IsMacOS())
            error.WriteLine("note: --drain-on battery and lid read macOS's pmset and ioreg, so they never drain here; --drain-file works everywhere");
    }

    /// <summary>The reason first, on its own line, then the usage: the usage names every flag, so alone it does not say which argument was wrong.</summary>
    private static RunnerSettings? Fail(TextWriter error, string reason)
    {
        error.WriteLine(reason);
        error.WriteLine(Usage);
        return null;
    }

    private sealed class Options
    {
        public IPEndPoint? Listen;
        public List<string>? Images;
        public string? Egress;
        // derive: default ceiling for a laptop sharing its container engine; --max-containers sets the real limit.
        public int Max = 8;
        public List<string> Hosts = [];
        public List<string> Roots = [];
        public List<string> Outside = [];
        public List<string> Forwards = [];
        public List<string> ServiceImages = [];
        public string? FallbackHost;
        public int MaxBundleMb = (int)(RunnerPolicy.DefaultMaxBundleBytes / (1024 * 1024));
        public bool KeepAwake;
        public string DrainOn = "";
        public string? DrainFile;
        public string HostSource = "auto";
        public string Slice = WalledSlice.Default;
        public string CgroupRoot = "/sys/fs/cgroup";
        public List<string> CodexHomes = [];
    }
}
