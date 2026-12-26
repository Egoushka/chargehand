using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>What one confined check run gets: a folder of its own for the records a later run may skip work on, a temporary directory of its own,
/// and the argv that keeps it from writing anywhere else.</summary>
internal sealed record CheckStage(string Root, string Warm, string Temp);

/// <summary>The stores a landing skips work on, split by who may write. A check writes only its own stage; the trusted store is written here, from the
/// stage of a run on the tree that landed, and by nothing else. Layout under a stage (what the checks write): <c>testdeps/deps/TOOL/SLOT.json</c>,
/// <c>files/landing/KEY</c>, <c>tests/KEY.json</c>. The trusted store is the same, except that a dependency record is one file per promotion under
/// <c>SLOT.json.d/</c>, named by its content, so two landings never overwrite each other.</summary>
internal sealed partial class CheckStores(string root)
{
    /// <summary>A dependency record lists a test's inputs; one larger than this is not a record.</summary>
    private const long RecordLimit = 8 << 20;

    private static readonly TimeSpan Kept = TimeSpan.FromDays(7);   // as long as the readers believe a record

    public string Trusted => Path.Combine(root, "trusted");

    private string Stages => Path.Combine(root, "stage");

    public CheckStage Open(string landing, string tree)
    {
        var attempt = Path.Combine(Stages, landing, Short(tree) + "-" + Guid.NewGuid().ToString("N")[..8]);
        var temp = Path.Combine(Path.GetTempPath(), "land-" + Guid.NewGuid().ToString("N")[..8]);   // short: tests bind sockets under it
        var stage = new CheckStage(attempt, Path.Combine(attempt, "warm"), temp);
        Directory.CreateDirectory(stage.Warm);
        Directory.CreateDirectory(stage.Temp);
        Directory.CreateDirectory(Trusted);
        return stage;
    }

    /// <summary>After a run: its temporary files go, and so does the stage of a run that did not pass.</summary>
    public static void Close(CheckStage stage, bool passed)
    {
        Delete(stage.Temp);
        if (!passed)
            Delete(stage.Root);
    }

    /// <summary>Moves the records of every passing run on <paramref name="tree"/> into the trusted store. A file that is not exactly what a check writes
    /// (another name, a link, a second name, too large, not JSON) is left behind. Returns how many records went in.</summary>
    public int Promote(string landing, string tree)
    {
        var from = Path.Combine(Stages, landing);
        if (!Directory.Exists(from))
            return 0;
        var moved = 0;
        foreach (var attempt in Directory.EnumerateDirectories(from, Short(tree) + "-*"))
        {
            var warm = Path.Combine(attempt, "warm");
            foreach (var file in Files(warm))
                moved += Take(warm, file) ? 1 : 0;
        }
        return moved;
    }

    public void Drop(string landing) => Delete(Path.Combine(Stages, landing));

    /// <summary>A service that starts holds no run: every stage is left over. The trusted store loses what no reader would believe any more.</summary>
    public void Start()
    {
        Delete(Stages);
        foreach (var file in Files(Trusted).Where(f => DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > Kept))
            File.Delete(file);
    }

    private static string Short(string tree) => tree.Length > 12 ? tree[..12] : tree;

    private static IEnumerable<string> Files(string dir) => Directory.Exists(dir)
        ? Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
        : [];

    [GeneratedRegex(@"\Atestdeps/deps/[0-9a-f]{12}/[^/]+\.[0-9a-f]{8}\.json\z")]
    private static partial Regex DependencyRecord();

    [GeneratedRegex(@"\A(files/landing/[0-9a-f]{64}|tests/[0-9a-f]{24}\.json)\z")]
    private static partial Regex Pass();

    private bool Take(string warm, string file)
    {
        var name = Path.GetRelativePath(warm, file).Replace(Path.DirectorySeparatorChar, '/');
        var record = DependencyRecord().IsMatch(name);
        if (!record && !Pass().IsMatch(name))
            return false;
        try
        {
            var bytes = Read(file);
            if (bytes is null || !WellFormed(bytes, record))
                return false;
            var to = Path.Combine(Trusted, name);
            if (record)
                to = Path.Combine(to + ".d", Convert.ToHexStringLower(SHA256.HashData(bytes)));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            var next = to + ".new";
            File.WriteAllBytes(next, bytes);
            File.Move(next, to, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private static byte[]? Read(string file)
    {
        using var handle = LinuxCalls.OpenNoLinks(file, LinuxCalls.ReadOnly | LinuxCalls.NonBlocking);
        if (!LinuxCalls.IsOwnFile(handle))
            return null;
        var length = RandomAccess.GetLength(handle);
        if (length > RecordLimit)
            return null;
        var bytes = new byte[length];
        return RandomAccess.Read(handle, bytes, 0) == length ? bytes : null;
    }

    /// <summary>A dependency record is a list of objects; a pass is an object with the time it was made.</summary>
    private static bool WellFormed(byte[] bytes, bool record)
    {
        using var json = JsonDocument.Parse(bytes);
        var root = json.RootElement;
        return record
            ? root.ValueKind == JsonValueKind.Array && root.EnumerateArray().All(r => r.ValueKind == JsonValueKind.Object)
            : root.ValueKind == JsonValueKind.Object && root.TryGetProperty("at", out var at) && at.ValueKind == JsonValueKind.Number;
    }

    private static void Delete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left for the next start.
        }
    }
}
