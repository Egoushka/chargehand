using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Chargehand.Kernel;

/// <summary>The Rust build of <see cref="DiffScan"/> (native/diffscan), called over one JSON-in, JSON-out C function. Every method returns null when the library
/// is not there, cannot load or answers with an error, and <see cref="DiffScan"/> then runs its C# implementation, so a missing library changes speed, not results.
/// <c>CHARGEHAND_DIFFSCAN_NATIVE=off</c> turns it off; a path there names the file to load.</summary>
internal static unsafe class DiffScanNative
{
    private const string LibraryName = "chargehand_diffscan";
    private static readonly Lazy<bool> Loaded = new(Load);

    internal static bool IsAvailable => Loaded.Value;

    private static delegate* unmanaged<byte*, nuint, nuint*, byte*> call;
    private static delegate* unmanaged<byte*, nuint, void> free;

    private static bool Load()
    {
        var setting = Environment.GetEnvironmentVariable("CHARGEHAND_DIFFSCAN_NATIVE");
        if (string.Equals(setting, "off", StringComparison.OrdinalIgnoreCase))
            return false;
        var file = OperatingSystem.IsWindows() ? $"{LibraryName}.dll" : OperatingSystem.IsMacOS() ? $"lib{LibraryName}.dylib" : $"lib{LibraryName}.so";
        var path = string.IsNullOrEmpty(setting) ? Path.Combine(AppContext.BaseDirectory, file) : setting;
        if (!NativeLibrary.TryLoad(path, out var handle)
            || !NativeLibrary.TryGetExport(handle, "diffscan_call", out var callAddress)
            || !NativeLibrary.TryGetExport(handle, "diffscan_free", out var freeAddress))
            return false;
        call = (delegate* unmanaged<byte*, nuint, nuint*, byte*>)callAddress;
        free = (delegate* unmanaged<byte*, nuint, void>)freeAddress;
        return true;
    }

    private static JsonElement? Invoke(Action<Utf8JsonWriter> write)
    {
        if (!Loaded.Value)
            return null;
        try
        {
            var buffer = new System.Buffers.ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                write(writer);
                writer.WriteEndObject();
            }
            nuint outLength;
            byte* result;
            fixed (byte* input = buffer.WrittenSpan)
                result = call(input, (nuint)buffer.WrittenCount, &outLength);
            if (result == null)
                return null;
            try
            {
                using var document = JsonDocument.Parse(new ReadOnlySpan<byte>(result, (int)outLength).ToArray());
                var root = document.RootElement.Clone();
                return root.TryGetProperty("error", out _) ? null : root;
            }
            finally
            {
                free(result, outLength);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static void Strings(Utf8JsonWriter w, string name, IReadOnlyList<string> values)
    {
        w.WriteStartArray(name);
        foreach (var v in values)
            w.WriteStringValue(v);
        w.WriteEndArray();
    }

    private static List<string> ReadStrings(JsonElement array) => [.. array.EnumerateArray().Select(e => e.GetString()!)];

    internal static IReadOnlyList<ScanFinding>? Scan(string diff, IReadOnlyList<string> literals, IReadOnlyList<string> paths)
    {
        var r = Invoke(w =>
        {
            w.WriteString("op", "scan");
            w.WriteString("diff", diff);
            Strings(w, "literals", literals);
            Strings(w, "paths", paths);
        });
        return r?.GetProperty("findings").EnumerateArray()
            .Select(f => new ScanFinding(f.GetProperty("kind").GetString()!, f.GetProperty("path").GetString())).ToList();
    }

    internal static IReadOnlyList<string>? ScanText(string text, IReadOnlyList<string> literals)
    {
        var r = Invoke(w =>
        {
            w.WriteString("op", "scan_text");
            w.WriteString("text", text);
            Strings(w, "literals", literals);
        });
        return r is null ? null : ReadStrings(r.Value.GetProperty("kinds"));
    }

    internal static (string Text, IReadOnlyList<string> Kinds)? Redact(string text, IReadOnlyList<string> literals)
    {
        var r = Invoke(w =>
        {
            w.WriteString("op", "redact");
            w.WriteString("text", text);
            Strings(w, "literals", literals);
            // The JSON-escaped form is the serializer's to name (see the test that pins JsonEncodedText), so it is computed here.
            Strings(w, "escaped", [.. literals.Select(l => JsonEncodedText.Encode(l).Value)]);
        });
        return r is null ? null : (r.Value.GetProperty("text").GetString()!, ReadStrings(r.Value.GetProperty("kinds")));
    }

    internal static IReadOnlyList<string>? CiPaths(IReadOnlyList<string> paths)
    {
        var r = Invoke(w =>
        {
            w.WriteString("op", "ci_paths");
            Strings(w, "paths", paths);
        });
        return r is null ? null : ReadStrings(r.Value.GetProperty("paths"));
    }
}
