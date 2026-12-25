using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Chargehand.Modules.Landing.Engine;

internal static partial class ProofUnits
{
    private static HashSet<string> AutoCovers(string unitFile, Dictionary<string, ProofFile> files, Func<string, string> cat, Ctx ctx)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { unitFile };
        var followed = new HashSet<string>(StringComparer.Ordinal) { unitFile };
        var todo = new Stack<string>();
        todo.Push(unitFile);
        while (todo.Count > 0)
        {
            var p = todo.Pop();
            if (!IsScript(p, files, cat))
                continue;
            var (direct, bulk) = ctx.Names(p);
            seen.UnionWith(direct);
            if (ctx.Dispatchers.Contains(p)) // its table names every tool: what it names outright is covered, none of it followed
                continue;
            seen.UnionWith(bulk);
            foreach (var q in direct.OrderBy(q => q, StringComparer.Ordinal))
                if (followed.Add(q))
                    todo.Push(q);
        }
        return seen;
    }

    private static bool FetchesDependencies(string unitText, HashSet<string> paths, Func<string, string> cat, Dictionary<string, ProofFile> files)
    {
        if (DockerDaemonRe.IsMatch(unitText) || CliFetchRe.IsMatch(unitText))
            return true;
        if (FetchCmd["go.mod"].IsMatch(unitText) && NeedsNewerGo(paths, cat, files))
            return true;
        var named = TokenRe.Matches(unitText).Select(m => m.Value).Where(t => t.Trim('/').Contains('/'))
            .Select(t => t.TrimEnd('/')).ToHashSet(StringComparer.Ordinal);
        foreach (var (name, cmd) in FetchCmd)
        {
            if (!cmd.IsMatch(unitText))
                continue;
            foreach (var p in paths)
            {
                var d = DirName(p);
                var near = d.Length == 0 || named.Any(n => d == n || d.StartsWith(n + "/", StringComparison.Ordinal) || n.StartsWith(d + "/", StringComparison.Ordinal) || n == p);
                if (BaseName(p) == name && near && ManifestDeps[name].IsMatch(cat(p)))
                    return true;
            }
        }
        return false;
    }

    private static bool NeedsNewerGo(HashSet<string> paths, Func<string, string> cat, Dictionary<string, ProofFile> files)
    {
        (int Major, int Minor)? max = null;
        foreach (var p in files.Keys)
        {
            if (!p.EndsWith("/runner/Dockerfile", StringComparison.Ordinal))
                continue;
            foreach (Match m in RunnerGoRe.Matches(cat(p)))
            {
                var val = (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
                if (max is null || val.CompareTo(max.Value) > 0)
                    max = val;
            }
        }
        if (max is null)
            return false;
        foreach (var p in paths)
        {
            if (BaseName(p) != "go.mod")
                continue;
            var m = GoDirectiveRe.Match(cat(p));
            if (m.Success)
            {
                var val = (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
                if (val.CompareTo(max.Value) > 0)
                    return true;
            }
        }
        return false;
    }

    private static string[] SplitExtension(string name)
    {
        var dot = name.LastIndexOf('.');
        if (dot <= 0)
            return [name, ""];
        return [name[..dot], name[dot..]];
    }

    private static string BaseName(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }

    private static string DirName(string path)
    {
        var slash = path.LastIndexOf('/');
        if (slash < 0)
            return "";
        return slash == 0 ? "/" : path[..slash];
    }

    private static bool At(string text, int at, string value) =>
        at >= 0 && at + value.Length <= text.Length && string.CompareOrdinal(text, at, value, 0, value.Length) == 0;

    private static string Join(string a, string b) => a.Length == 0 || b.StartsWith('/') ? b : a.EndsWith('/') ? a + b : a + "/" + b;

    private static string NormPath(string path)
    {
        var absolute = path.StartsWith('/');
        var parts = new List<string>();
        foreach (var seg in path.Split('/'))
        {
            if (seg.Length == 0 || seg == ".")
                continue;
            if (seg == "..")
            {
                if (parts.Count > 0 && parts[^1] != "..")
                    parts.RemoveAt(parts.Count - 1);
                else if (!absolute)
                    parts.Add("..");
            }
            else
                parts.Add(seg);
        }
        var joined = string.Join('/', parts);
        return absolute ? "/" + joined : joined.Length == 0 ? "." : joined;
    }

    private sealed class Utf8Comparer : IComparer<string>
    {
        public static readonly Utf8Comparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y))
                return 0;
            if (x is null)
                return -1;
            if (y is null)
                return 1;
            return Encoding.UTF8.GetBytes(x).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(y));
        }
    }

    /// <summary>Reads committed blobs through one long-lived <c>git cat-file --batch</c>.</summary>
    internal sealed class BlobReader : IDisposable
    {
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);

        private readonly Process _process;
        private readonly Stream _input;
        private readonly Stream _output;
        private readonly Dictionary<string, byte[]> _cache = new(StringComparer.Ordinal);

        public BlobReader(ServiceRepo repo)
        {
            var psi = new ProcessStartInfo("git")
            {
                WorkingDirectory = repo.Dir,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("cat-file");
            psi.ArgumentList.Add("--batch");
            _process = Process.Start(psi) ?? throw new InvalidOperationException("could not start git cat-file");
            _input = _process.StandardInput.BaseStream;
            _output = _process.StandardOutput.BaseStream;
            _ = _process.StandardError.ReadToEndAsync(CancellationToken.None);
        }

        public string Text(string sha) => Encoding.UTF8.GetString(Bytes(sha));

        public string TextStrict(string sha) => StrictUtf8.GetString(Bytes(sha));

        public byte[] Bytes(string sha)
        {
            if (_cache.TryGetValue(sha, out var cached))
                return cached;
            var req = Encoding.UTF8.GetBytes(sha + "\n");
            _input.Write(req);
            _input.Flush();
            var header = Encoding.UTF8.GetString(ReadLine()).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (header.Length < 3 || header[1] != "blob" || !int.TryParse(header[2], NumberStyles.None, CultureInfo.InvariantCulture, out var size))
                throw new InvalidOperationException($"git cat-file: no blob {sha}");
            var data = new byte[size];
            var offset = 0;
            while (offset < data.Length)
            {
                var read = _output.Read(data, offset, data.Length - offset);
                if (read == 0)
                    throw new EndOfStreamException("git cat-file closed its output");
                offset += read;
            }
            if (ReadByte() != '\n')
                throw new InvalidOperationException("git cat-file: malformed response");
            _cache[sha] = data;
            return data;
        }

        private int ReadByte()
        {
            var one = new byte[1];
            return _output.Read(one, 0, 1) == 0 ? -1 : one[0];
        }

        private byte[] ReadLine()
        {
            var line = new List<byte>();
            while (true)
            {
                var b = ReadByte();
                if (b < 0)
                    throw new EndOfStreamException("git cat-file closed its output");
                if (b == '\n')
                    return [.. line];
                line.Add((byte)b);
            }
        }

        public void Dispose()
        {
            try
            {
                _input.Close();
            }
            catch (IOException)
            {
                // Already closed.
            }
            try
            {
                if (!_process.WaitForExit(1000))
                    _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Exited already.
            }
            _process.Dispose();
        }
    }
}
