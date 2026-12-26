using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace Chargehand.TestEnvironment;

/// <summary>
/// Git repositories for tests: each distinct history is built once per test process and copied for every case that asks for it, so a case pays
/// for a directory copy instead of a dozen git processes. A case only ever writes to its own copy, bare remotes included. This is the one place
/// in the tests that makes a repository from nothing: scripts/test-git-guard.py refuses it elsewhere.
/// </summary>
internal static class GitTemplate
{
    private static readonly ConcurrentDictionary<string, Lazy<(string Root, object? Value)>> Built = new(StringComparer.Ordinal);
    private static readonly Lazy<string> Home = new(MakeHome);

    /// <summary>
    /// Fills <paramref name="destination"/> with a copy of the template for <paramref name="key"/>, building it first if no case has yet.
    /// <paramref name="build"/> makes the repositories under the directory it is given and returns what the test needs to know about them
    /// (commit ids, never a path). Two calls share a key only when they build the same history. Paths that git writes into a config, such as a
    /// clone's <c>origin</c>, are moved to the copy; committed content must not name the directory it was built in.
    /// </summary>
    public static T Copy<T>(string key, string destination, Func<string, T> build)
    {
        var entry = Built.GetOrAdd(key, _ => new Lazy<(string, object?)>(() => Build(build)));
        (string Root, object? Value) template;
        try
        {
            template = entry.Value;
        }
        catch
        {
            // The case that hit the failure fails; the next one builds again, as it would without a template.
            Built.TryRemove(new(key, entry));
            throw;
        }
        CopyTree(template.Root, destination, Encoding.UTF8.GetBytes(template.Root), Encoding.UTF8.GetBytes(destination), inObjects: false);
        return (T)template.Value!;
    }

    /// <summary>An empty repository at <paramref name="path"/>; a null <paramref name="branch"/> takes git's own default.</summary>
    public static string Init(string path, string? branch = "main", bool bare = false)
    {
        Copy($"empty:{branch}:{bare}", path, root =>
        {
            Git(root, ["init", "-q", .. bare ? ["--bare"] : Array.Empty<string>(), .. branch is null ? Array.Empty<string>() : ["-b", branch]], input: null);
            return true;
        });
        return path;
    }

    /// <summary>Writes a long history with one git process: <paramref name="stream"/> is <c>git fast-import</c> input.</summary>
    public static void Import(string repo, string stream) => Git(repo, ["fast-import", "--quiet"], stream);

    /// <summary>
    /// The part of a template key that stands for a build step. A step that captures nothing does the same thing for every case, so its method
    /// names it. Null for a step that captures a value: what it writes may differ between cases, so its result must not be shared.
    /// </summary>
    public static string? KeyOf(Delegate? step)
    {
        if (step is null)
            return "-";
        var closure = step.Target?.GetType();
        if (closure is not null && (!closure.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)
            || closure.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Length > 0))
            return null;
        return $"{step.Method.DeclaringType?.FullName}/{step.Method.MetadataToken}";
    }

    private static (string Root, object? Value) Build<T>(Func<string, T> build)
    {
        var root = Directory.CreateDirectory(Path.Combine(Home.Value, Guid.NewGuid().ToString("N"))).FullName;
        var value = build(root);
        // git's sample hooks are never run and would be most of what each copy carries.
        foreach (var sample in Directory.EnumerateFiles(root, "*.sample", SearchOption.AllDirectories).Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "hooks").ToList())
            File.Delete(sample);
        return (root, value);
    }

    private static void CopyTree(string from, string to, byte[] oldRoot, byte[] newRoot, bool inObjects)
    {
        Directory.CreateDirectory(to);
        foreach (var entry in new DirectoryInfo(from).EnumerateFileSystemInfos())
        {
            var target = Path.Combine(to, entry.Name);
            if (entry.LinkTarget is { } link)
            {
                // Such a link would lead a case back into the shared template.
                if (link.StartsWith(Encoding.UTF8.GetString(oldRoot), StringComparison.Ordinal))
                    throw new InvalidOperationException($"the template link {entry.FullName} points into the directory it was built in");
                File.CreateSymbolicLink(target, link);
            }
            else if (entry is DirectoryInfo)
                CopyTree(entry.FullName, target, oldRoot, newRoot, inObjects || entry.Name == "objects");
            else
                CopyFile(entry.FullName, target, oldRoot, newRoot, inObjects);
        }
    }

    private static void CopyFile(string from, string to, byte[] oldRoot, byte[] newRoot, bool inObjects)
    {
        // A hook this process wrote can fail to start with ETXTBSY (see ScriptFile.Seal), so a child writes the executables.
        var executable = !OperatingSystem.IsWindows() && (File.GetUnixFileMode(from) & UnixFileMode.UserExecute) != 0;
        if (executable)
            Run("cp", Path.GetDirectoryName(to)!, ["-p", from, to], input: null);
        else
            File.Copy(from, to);
        // Objects name no directory; objects/info/alternates does, and is not rewritten.
        if (inObjects && Path.GetFileName(from) != "alternates")
            return;
        var content = File.ReadAllBytes(to);
        if (content.AsSpan().IndexOf(oldRoot) < 0)
            return;
        if (executable || inObjects)
            throw new InvalidOperationException($"the template file {from} names the directory it was built in");
        File.WriteAllText(to, Encoding.UTF8.GetString(content).Replace(Encoding.UTF8.GetString(oldRoot), Encoding.UTF8.GetString(newRoot), StringComparison.Ordinal));
    }

    private static string MakeHome()
    {
        var home = Directory.CreateTempSubdirectory("chargehand-git-templates-").FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Directory.Delete(home, recursive: true);
        return home;
    }

    private static void Git(string dir, string[] args, string? input) => Run("git", dir, args, input);

    private static void Run(string program, string dir, string[] args, string? input)
    {
        var psi = new ProcessStartInfo(program) { WorkingDirectory = dir, RedirectStandardError = true, RedirectStandardInput = input is not null };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        psi.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        psi.Environment["GIT_CONFIG_SYSTEM"] = "/dev/null";
        using var process = Process.Start(psi)!;
        var error = process.StandardError.ReadToEndAsync();
        if (input is not null)
        {
            process.StandardInput.Write(input);
            process.StandardInput.Close();
        }
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{program} {string.Join(' ', args)} exited {process.ExitCode}: {error.Result}");
    }
}
