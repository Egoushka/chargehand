using System.Text.Json;
using System.Text.Json.Serialization;

namespace Chargehand.Modules.Economics.Api;

/// <summary>One work class of the owner's models policy: the engines it may use in order, the free task it may go to first, and the opening words that name it. A <c>tag</c> marks an earned (Opus) class.</summary>
public sealed record RungClass(IReadOnlyList<string>? Chain = null, string? FreeTask = null, bool FreeFirst = false, IReadOnlyList<string>? Prefixes = null, string? Tag = null);

/// <summary>How a brief with no opening word is classed: the default class, the read-only class, the verbs that make a build and the phrases that make a read; <c>Order</c> is the order the classes are tried.</summary>
public sealed record RungRoute(string DefaultClass = "build", string ReadOnlyClass = "read", IReadOnlyList<string>? BuildVerbs = null, IReadOnlyList<string>? ReadOnly = null, IReadOnlyList<string>? Order = null);

/// <summary>A work kind: the class it is, and its data class (<c>public</c> may use a public free model).</summary>
public sealed record RungKind(string ModelClass = "", string Data = "any");

/// <summary>
/// Everything the rung decision reads, kept in chargehand so there is one place that holds it (ADR 0095): the classes and route words of the models policy, the work kinds, the owner's tag rules, the
/// intake rules in their own words, the step-ups outcomes taught (<c>Up</c>, per <c>kind:NAME</c> or <c>class:NAME</c>) and the two cost settings that turn a free route off.
/// </summary>
public sealed record RungData
{
    public IReadOnlyDictionary<string, RungClass> Classes { get; init; } = new Dictionary<string, RungClass>();

    public RungRoute Route { get; init; } = new();

    public IReadOnlyDictionary<string, RungKind> Kinds { get; init; } = new Dictionary<string, RungKind>();

    /// <summary>A tag the owner pinned to an engine.</summary>
    public IReadOnlyDictionary<string, string> Tags { get; init; } = new Dictionary<string, string>();

    public IReadOnlyDictionary<string, int> Up { get; init; } = new Dictionary<string, int>();

    public IReadOnlyList<string> Rules { get; init; } = [];

    /// <summary>Engines beyond the four rungs of the ladder that the policy names (a class's chain may start with one, and a pin to one is honoured); they sit outside "step up" and "at most".</summary>
    public IReadOnlyList<string> Engines { get; init; } = [];

    /// <summary>The owner's share per engine. A share of zero turns the engine off by default: a class that would start on it starts on its next rung instead. A pin still returns it. Any other share leaves it on.</summary>
    public IReadOnlyDictionary<string, double> ModelShare { get; init; } = new Dictionary<string, double>();

    /// <summary>False turns every untagged class's free route off.</summary>
    public bool? FreeFirst { get; init; }

    public IReadOnlyDictionary<string, bool> ClassFreeFirst { get; init; } = new Dictionary<string, bool>();

    /// <summary>The same data with every collection a JSON read left out put back to empty: the source-generated reader leaves a field the JSON does not name null, whatever its initializer says.</summary>
#pragma warning disable CS8601, CS8604 // the reader's nulls are exactly what this puts right
    public RungData Whole() => this with
    {
        Classes = Classes ?? new Dictionary<string, RungClass>(),
        Route = Route ?? new RungRoute(),
        Kinds = Kinds ?? new Dictionary<string, RungKind>(),
        Tags = Tags ?? new Dictionary<string, string>(),
        Up = Up ?? new Dictionary<string, int>(),
        Rules = Rules ?? [],
        ClassFreeFirst = ClassFreeFirst ?? new Dictionary<string, bool>(),
        Engines = Engines ?? [],
        ModelShare = ModelShare ?? new Dictionary<string, double>(),
    };
#pragma warning restore CS8601, CS8604
}

/// <summary>The rung data in one JSON file in the state directory, written whole through a temporary file; a file that cannot be read reads as empty, which routes everything to the default engine.</summary>
public sealed class RungStore(string path)
{
    private readonly object _lock = new();

    public RungData Read()
    {
        lock (_lock)
            return Load();
    }

    /// <summary>Stores <paramref name="data"/> and returns it whole.</summary>
    public RungData Replace(RungData data)
    {
        lock (_lock)
        {
            var whole = data.Whole();
            Save(whole);
            return whole;
        }
    }

    /// <summary>Sets the step-ups taught for <paramref name="key"/>; zero removes the entry. Returns the whole data.</summary>
    public RungData SetUp(string key, int steps)
    {
        lock (_lock)
        {
            var data = Load();
            var up = data.Up.ToDictionary(p => p.Key, p => p.Value);
            if (steps <= 0)
                up.Remove(key);
            else
                up[key] = steps;
            data = data with { Up = up };
            Save(data);
            return data;
        }
    }

    private RungData Load()
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllText(path), RungJsonContext.Default.RungData)?.Whole() ?? new RungData() : new RungData();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // An unreadable file is kept aside as .bad, so the next upload does not silently overwrite the only copy of what the caller sent.
            try
            {
                if (e is JsonException)
                    File.Move(path, path + ".bad", overwrite: true);
            }
            catch (Exception m) when (m is IOException or UnauthorizedAccessException)
            {
                // Left in place: the data is empty either way.
            }
            return new RungData();
        }
    }

    private void Save(RungData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(data, RungJsonContext.Default.RungData));
        File.Move(temporary, path, overwrite: true);
    }
}

/// <summary>What <c>POST /v1/route/rungs/up</c> takes: the step-up key (<c>kind:NAME</c> or <c>class:NAME</c>), or a <c>kind</c> or <c>class</c> to make it from; zero steps clears it.</summary>
public sealed record RungUp(string? Key = null, string? Kind = null, string? Class = null, int? Steps = null);

/// <summary>What that route answers: the key, the steps set and every step-up held.</summary>
public sealed record RungUpAnswer(string Key, int Steps, IReadOnlyDictionary<string, int> Up);

/// <summary>The rung data and its calls in JSON without reflection (ADR 0060): snake_case, names read in any case, null fields left out.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(RungData))]
[JsonSerializable(typeof(RungAsk))]
[JsonSerializable(typeof(RungDecision))]
[JsonSerializable(typeof(RungUp))]
[JsonSerializable(typeof(RungUpAnswer))]
public sealed partial class RungJsonContext : JsonSerializerContext;
