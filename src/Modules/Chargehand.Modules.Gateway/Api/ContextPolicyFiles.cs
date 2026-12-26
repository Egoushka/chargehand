using System.Globalization;
using System.Text.Json;

namespace Chargehand.Modules.Gateway.Api;

/// <summary>The context policy data as it travels: the same shape a <c>context-policy.d/*.toml</c> file declares.</summary>
public sealed record ContextPolicyDocument(IReadOnlyList<ModelCapabilities> Models, IReadOnlyList<ContextPolicy> Policies);

/// <summary>What loading a policy directory or document gave: a set, or the reasons no set was made.</summary>
public sealed record ContextPolicyLoad(ContextPolicySet? Set, IReadOnlyList<string> Errors);

/// <summary>CE-1: <c>context-policy.d/*.toml</c> beside the profile declares model capabilities and the policies that match them.
/// Thresholds (trigger, clear_at_least) are never written here; <see cref="ContextPolicyEngine"/> derives them at run time.</summary>
public static class ContextPolicyFiles
{
    public const string DirectoryName = "context-policy.d";

    /// <summary>The directory beside <paramref name="profilePath"/> where the policy files live (the container's <c>/config/context-policy.d</c> with its profile at <c>/config/profile.json</c>).</summary>
    public static string DirectoryFor(string profilePath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(profilePath)) ?? Directory.GetCurrentDirectory(), DirectoryName);

    /// <summary>Every <c>*.toml</c> file in <paramref name="directory"/>, in name order. A missing or empty directory is no policy, not an error;
    /// any invalid row makes <see cref="ContextPolicyLoad.Set"/> null and lists every reason.</summary>
    public static ContextPolicyLoad Load(string directory)
    {
        if (!Directory.Exists(directory))
            return new ContextPolicyLoad(null, []);
        var files = Directory.GetFiles(directory, "*.toml").OrderBy(f => f, StringComparer.Ordinal).ToList();
        if (files.Count == 0)
            return new ContextPolicyLoad(null, []);
        var models = new List<ModelCapabilities>();
        var policies = new List<ContextPolicy>();
        var modelIds = new HashSet<string>(StringComparer.Ordinal);
        var policyNames = new HashSet<string>(StringComparer.Ordinal);
        var errors = new List<string>();
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            string text;
            try
            {
                text = File.ReadAllText(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{name}: {e.Message}");
                continue;
            }
            ReadInto(name, text, models, policies, modelIds, policyNames, errors);
        }
        return errors.Count > 0 ? new ContextPolicyLoad(null, errors) : new ContextPolicyLoad(new ContextPolicySet(policies, models), []);
    }

    /// <summary>Reads one file's text as if it were <paramref name="name"/> in the policy directory.</summary>
    public static ContextPolicyLoad Parse(string name, string text)
    {
        var models = new List<ModelCapabilities>();
        var policies = new List<ContextPolicy>();
        var errors = new List<string>();
        ReadInto(name, text, models, policies, new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal), errors);
        return errors.Count > 0 ? new ContextPolicyLoad(null, errors) : new ContextPolicyLoad(new ContextPolicySet(policies, models), []);
    }

    private static void ReadInto(string name, string text, List<ModelCapabilities> models, List<ContextPolicy> policies,
        HashSet<string> modelIds, HashSet<string> policyNames, List<string> errors)
    {
        IReadOnlyList<Dictionary<string, object>> modelRows;
        IReadOnlyList<Dictionary<string, object>> policyRows;
        try
        {
            (modelRows, policyRows) = ContextPolicyToml.Read(text);
        }
        catch (FormatException e)
        {
            errors.Add($"{name}: {e.Message}");
            return;
        }
        if (modelRows.Count == 0 && policyRows.Count == 0)
        {
            errors.Add($"{name}: no [[model]] or [[policy]] row");
            return;
        }
        for (var i = 0; i < modelRows.Count; i++)
        {
            var row = modelRows[i];
            var where = $"{name}: [[model]] {i + 1}";
            if (BuildModel(row, where, errors) is { } model)
            {
                if (!modelIds.Add(model.Model))
                    errors.Add($"{where}: model '{model.Model}' is declared more than once");
                else
                    models.Add(model);
            }
        }
        for (var i = 0; i < policyRows.Count; i++)
        {
            var row = policyRows[i];
            var where = $"{name}: [[policy]] {i + 1}";
            if (BuildPolicy(row, where, errors) is { } policy)
            {
                if (!policyNames.Add(policy.Name))
                    errors.Add($"{where}: policy '{policy.Name}' is declared more than once");
                else
                    policies.Add(policy);
            }
        }
    }

    private static ModelCapabilities? BuildModel(Dictionary<string, object> row, string where, List<string> errors)
    {
        var start = errors.Count;
        RejectUnknown(row, ModelKeys, where, errors);
        var model = RequiredString(row, "model", where, errors);
        var modelClass = RequiredString(row, "model_class", where, errors);
        var window = RequiredLong(row, "window_tokens", where, errors);
        var maxOutput = RequiredLong(row, "max_output_tokens", where, errors);
        ValidateWindow(window, maxOutput, where, errors);
        var editing = EnumValue(row, "context_editing", "none", ContextEditing, where, errors);
        var compaction = EnumValue(row, "compaction", "none", Compaction, where, errors);
        var caching = EnumValue(row, "caching", "none", Caching, where, errors);
        var prices = ReadPrices(row, where, errors);
        var dialect = ReadDialect(row, where, errors);
        if (errors.Count > start)
            return null;
        return new ModelCapabilities(model!, modelClass!, window!.Value, maxOutput!.Value, editing!.Value, compaction!.Value, caching!.Value, dialect,
            prices.Input, prices.Output, prices.CacheRead, prices.CacheWrite);
    }

    private static void ValidateWindow(long? window, long? maxOutput, string where, List<string> errors)
    {
        if (window is not null && window <= 0)
            errors.Add($"{where}: window_tokens must be above 0");
        if (maxOutput is not null && (maxOutput < 0 || (window is > 0 && maxOutput >= window)))
            errors.Add($"{where}: max_output_tokens must be 0 up to window_tokens");
    }

    private static (decimal Input, decimal Output, decimal CacheRead, decimal CacheWrite) ReadPrices(Dictionary<string, object> row, string where, List<string> errors) =>
        (OptionalDecimal(row, "input_per_mtok", 0m, where, errors) ?? 0m, OptionalDecimal(row, "output_per_mtok", 0m, where, errors) ?? 0m,
            OptionalDecimal(row, "cache_read_per_mtok", 0m, where, errors) ?? 0m, OptionalDecimal(row, "cache_write_per_mtok", 0m, where, errors) ?? 0m);

    private static NativeContextDialect? ReadDialect(Dictionary<string, object> row, string where, List<string> errors)
    {
        if (!row.TryGetValue("native", out var nativeValue))
            return null;
        if (nativeValue is not Dictionary<string, object> native)
        {
            errors.Add($"{where}: [model.native] must be a table");
            return null;
        }
        var at = $"{where}: [model.native]";
        RejectUnknown(native, NativeKeys, at, errors);
        var header = RequiredString(native, "beta_header_name", at, errors);
        var value = RequiredString(native, "beta_header_value", at, errors);
        var strategy = RequiredString(native, "strategy", at, errors);
        if (header is null || value is null || strategy is null)
            return null;
        return new NativeContextDialect(header, value, strategy, OptionalString(native, "request_field", "context_management") ?? "context_management",
            OptionalString(native, "edits_field", "edits") ?? "edits");
    }

    private static ContextPolicy? BuildPolicy(Dictionary<string, object> row, string where, List<string> errors)
    {
        var start = errors.Count;
        RejectUnknown(row, PolicyKeys, where, errors);
        var name = RequiredString(row, "name", where, errors);
        var match = ReadMatch(row, where, errors);
        var keep = RequiredLong(row, "keep_tool_uses", where, errors);
        var expected = RequiredLong(row, "expected_calls", where, errors);
        ValidateCounts(keep, expected, where, errors);
        var clearInputs = OptionalBool(row, "clear_tool_inputs", false, where, errors);
        var exclude = OptionalStringList(row, "exclude_tools", where, errors);
        var enabled = OptionalBool(row, "enabled", true, where, errors);
        if (errors.Count > start)
            return null;
        return new ContextPolicy(name!, match!, (int)keep!.Value, (int)expected!.Value, clearInputs ?? false, exclude ?? [], enabled ?? true);
    }

    private static ContextPolicyMatch? ReadMatch(Dictionary<string, object> row, string where, List<string> errors)
    {
        var model = OptionalString(row, "model", null);
        var modelClass = OptionalString(row, "model_class", null);
        var pool = OptionalString(row, "pool", null);
        var preset = OptionalString(row, "preset", null);
        var taskKind = OptionalString(row, "task_kind", null);
        if (model is null && modelClass is null && pool is null && preset is null && taskKind is null)
        {
            errors.Add($"{where}: a policy needs at least one match: model, model_class, pool, preset or task_kind");
            return null;
        }
        return new ContextPolicyMatch(model, modelClass, pool, preset, taskKind);
    }

    private static void ValidateCounts(long? keep, long? expected, string where, List<string> errors)
    {
        if (keep is not null && (keep < 0 || keep > int.MaxValue))
            errors.Add($"{where}: keep_tool_uses must be 0 or more");
        if (expected is not null && (expected <= 0 || expected > int.MaxValue))
            errors.Add($"{where}: expected_calls must be above 0");
    }

    private static readonly IReadOnlySet<string> ModelKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "model", "model_class", "window_tokens", "max_output_tokens", "context_editing", "compaction", "caching",
        "input_per_mtok", "output_per_mtok", "cache_read_per_mtok", "cache_write_per_mtok", "native",
    };

    private static readonly IReadOnlySet<string> NativeKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "beta_header_name", "beta_header_value", "strategy", "request_field", "edits_field",
    };

    private static readonly IReadOnlySet<string> PolicyKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "name", "model", "model_class", "pool", "preset", "task_kind", "keep_tool_uses", "expected_calls",
        "clear_tool_inputs", "exclude_tools", "enabled",
    };

    private static readonly IReadOnlyDictionary<string, ContextEditingMode> ContextEditing = new Dictionary<string, ContextEditingMode>(StringComparer.Ordinal)
    {
        ["none"] = ContextEditingMode.None,
        ["native"] = ContextEditingMode.Native,
        ["gateway"] = ContextEditingMode.Gateway,
    };

    private static readonly IReadOnlyDictionary<string, CompactionMode> Compaction = new Dictionary<string, CompactionMode>(StringComparer.Ordinal)
    {
        ["none"] = CompactionMode.None,
        ["native_on_demand"] = CompactionMode.NativeOnDemand,
        ["native_threshold"] = CompactionMode.NativeThreshold,
        ["client"] = CompactionMode.Client,
    };

    private static readonly IReadOnlyDictionary<string, CachingStyle> Caching = new Dictionary<string, CachingStyle>(StringComparer.Ordinal)
    {
        ["none"] = CachingStyle.None,
        ["explicit_breakpoints"] = CachingStyle.ExplicitBreakpoints,
        ["automatic_prefix"] = CachingStyle.AutomaticPrefix,
    };

    private static void RejectUnknown(Dictionary<string, object> row, IReadOnlySet<string> known, string where, List<string> errors)
    {
        foreach (var key in row.Keys.Where(k => !known.Contains(k)).OrderBy(k => k, StringComparer.Ordinal))
            errors.Add($"{where}: unknown key '{key}'");
    }

    private static string? RequiredString(Dictionary<string, object> row, string key, string where, List<string> errors)
    {
        var value = OptionalString(row, key, null);
        if (string.IsNullOrEmpty(value))
            errors.Add($"{where}: {key} is required");
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static string? OptionalString(Dictionary<string, object> row, string key, string? fallback)
    {
        if (!row.TryGetValue(key, out var raw))
            return fallback;
        return raw is string s ? s : fallback;
    }

    private static long? RequiredLong(Dictionary<string, object> row, string key, string where, List<string> errors)
    {
        if (!row.TryGetValue(key, out var raw))
        {
            errors.Add($"{where}: {key} is required");
            return null;
        }
        if (raw is string s && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        errors.Add($"{where}: {key} must be an integer");
        return null;
    }

    private static decimal? OptionalDecimal(Dictionary<string, object> row, string key, decimal fallback, string where, List<string> errors)
    {
        if (!row.TryGetValue(key, out var raw))
            return fallback;
        if (raw is string s && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0)
            return parsed;
        errors.Add($"{where}: {key} must be a number 0 or more");
        return null;
    }

    private static bool? OptionalBool(Dictionary<string, object> row, string key, bool fallback, string where, List<string> errors)
    {
        if (!row.TryGetValue(key, out var raw))
            return fallback;
        if (raw is string s && bool.TryParse(s, out var parsed))
            return parsed;
        errors.Add($"{where}: {key} must be true or false");
        return null;
    }

    private static IReadOnlyList<string>? OptionalStringList(Dictionary<string, object> row, string key, string where, List<string> errors)
    {
        if (!row.TryGetValue(key, out var raw))
            return [];
        if (raw is List<object> list && list.All(item => item is string))
            return [.. list.Cast<string>()];
        errors.Add($"{where}: {key} must be an array of strings");
        return null;
    }

    private static TEnum? EnumValue<TEnum>(Dictionary<string, object> row, string key, string fallback, IReadOnlyDictionary<string, TEnum> values, string where, List<string> errors)
        where TEnum : struct
    {
        var text = OptionalString(row, key, fallback) ?? fallback;
        if (values.TryGetValue(text, out var value))
            return value;
        errors.Add($"{where}: {key} must be one of {string.Join(", ", values.Keys)}");
        return null;
    }

    /// <summary>The document as one JSON line for the egress container's env file (no line break, no reflection).</summary>
    public static string ToJson(ContextPolicyDocument document) =>
        JsonSerializer.Serialize(document, GatewayJsonContext.Default.ContextPolicyDocument);

    /// <summary>Reads the env-file JSON back and validates it as strictly as a file.</summary>
    public static ContextPolicyLoad FromJson(string json)
    {
        ContextPolicyDocument? document;
        try
        {
            document = JsonSerializer.Deserialize(json, GatewayJsonContext.Default.ContextPolicyDocument);
        }
        catch (JsonException e)
        {
            return new ContextPolicyLoad(null, [$"context policy JSON: {e.Message}"]);
        }
        if (document is null)
            return new ContextPolicyLoad(null, ["context policy JSON is empty"]);
        return Validate(document, "context policy JSON");
    }

    /// <summary>Checks a document that came from anywhere (the env file, a test) has unique model ids, unique policy names and sane values, then builds the set.</summary>
    public static ContextPolicyLoad Validate(ContextPolicyDocument document, string where)
    {
        var errors = new List<string>();
        var models = new List<ModelCapabilities>();
        var policies = new List<ContextPolicy>();
        var modelIds = new HashSet<string>(StringComparer.Ordinal);
        var policyNames = new HashSet<string>(StringComparer.Ordinal);
        if (document.Models is null || document.Policies is null)
            return new ContextPolicyLoad(null, [$"{where}: models and policies are required"]);
        foreach (var model in document.Models)
        {
            if (model is null || !ValidModel(model, where, errors))
                continue;
            if (!modelIds.Add(model.Model))
                errors.Add($"{where}: model '{model.Model}' is declared more than once");
            else
                models.Add(model);
        }
        foreach (var policy in document.Policies)
        {
            if (policy is null || !ValidPolicy(policy, where, errors))
                continue;
            if (!policyNames.Add(policy.Name))
                errors.Add($"{where}: policy '{policy.Name}' is declared more than once");
            else
                policies.Add(policy);
        }
        return errors.Count > 0 ? new ContextPolicyLoad(null, errors) : new ContextPolicyLoad(new ContextPolicySet(policies, models), []);
    }

    private static bool ValidModel(ModelCapabilities model, string where, List<string> errors)
    {
        if (string.IsNullOrEmpty(model.Model) || string.IsNullOrEmpty(model.ModelClass) || model.WindowTokens <= 0 || model.MaxOutputTokens < 0
            || model.MaxOutputTokens >= model.WindowTokens)
        {
            errors.Add($"{where}: model '{model.Model}' has invalid values");
            return false;
        }
        if (model.InputPerMtok < 0 || model.OutputPerMtok < 0 || model.CacheReadPerMtok < 0 || model.CacheWritePerMtok < 0)
        {
            errors.Add($"{where}: model '{model.Model}' has invalid prices");
            return false;
        }
        return true;
    }

    private static bool ValidPolicy(ContextPolicy policy, string where, List<string> errors)
    {
        if (string.IsNullOrEmpty(policy.Name) || policy.KeepToolUses < 0 || policy.ExpectedCalls <= 0 || policy.Match is null)
        {
            errors.Add($"{where}: policy '{policy.Name}' has invalid values or no match");
            return false;
        }
        if (policy.Match.Model is null && policy.Match.ModelClass is null && policy.Match.Pool is null && policy.Match.Preset is null && policy.Match.TaskKind is null)
        {
            errors.Add($"{where}: policy '{policy.Name}' has no match");
            return false;
        }
        return true;
    }
}
