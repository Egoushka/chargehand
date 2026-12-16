using Chargehand.Contracts;
using Chargehand.Kernel;

namespace Chargehand.Modules.Research.Api;

/// <summary>One <c>[[rule]]</c> row: what the worker is told, and the path globs that scope it (none: it always applies).</summary>
public sealed record Rule(string Id, string Text, IReadOnlyList<string> Paths, bool HasCommandScope)
{
    /// <summary>
    /// An empty scope always applies; a path scope applies when a task path matches one of its globs. A scope of commands alone names
    /// what a worker runs, which a task's paths cannot tell, so it is not selected here.
    /// </summary>
    public bool AppliesTo(IReadOnlyList<string> taskPaths) =>
        Paths.Count > 0 ? taskPaths.Any(p => Paths.Any(g => RuleGlob.Matches(g, p))) : !HasCommandScope;
}

/// <summary>The rules chosen for one task: the instruction text the worker carries and one chain block per rule (<c>rule/&lt;id&gt;</c>).</summary>
public sealed record RuleSelection(IReadOnlyList<Rule> Rules)
{
    public static readonly RuleSelection None = new([]);

    public const string InstructionKey = "chargehand-rules";

    /// <summary>Null when no rule applies, so a run without rules sends the instructions it always sent.</summary>
    public string? Instruction => Rules.Count == 0 ? null
        : "Rules that apply to this task:\n" + string.Join("\n", Rules.Select(r => $"- [{r.Id}] {string.Join(' ', r.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}"));

    public IEnumerable<PromptBlock> Blocks => Rules.Select(r => PromptBlock.Create($"rule/{r.Id}", "1", r.Text));
}

/// <summary>The rows of a rules file (the agent-checks <c>rule</c> kind), read from the profile's <c>rules_file</c> on every run.</summary>
public sealed class RuleSet(IReadOnlyList<Rule> rules)
{
    public IReadOnlyList<Rule> Rules => rules;

    /// <summary>Null or empty path: no rules file, nothing changes. A file that is missing or malformed fails the run, since rules read as absent would be a worker running without them unseen.</summary>
    public static RuleSet Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new RuleSet([]);
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            throw new ChargehandException(ErrorCode.Internal, $"rules_file cannot be read: {e.Message}",
                "Fix the profile's rules_file, or remove it to run without rules.");
        }
    }

    public static RuleSet Parse(string toml)
    {
        var rows = new List<Rule>();
        foreach (var row in RuleToml.Rows(toml))
        {
            var id = Text(row, "id");
            var text = Text(row, "text");
            if (id is null || text is null)
                throw new FormatException("rules file: a [[rule]] row needs a non-empty id and text.");
            if (rows.Any(r => r.Id == id))
                throw new FormatException($"rules file: rule id '{id}' appears twice.");
            var scope = Scope(row, id);
            rows.Add(new Rule(id, text, Strings(scope, "paths"), Strings(scope, "commands").Count > 0));
        }

        return new RuleSet(rows);
    }

    /// <summary>The rules for a task that touches <paramref name="taskPaths"/> (repository-relative; null: the task names none), in file order.</summary>
    public RuleSelection For(IReadOnlyList<string>? taskPaths) =>
        rules.Where(r => r.AppliesTo(taskPaths ?? [])).ToList() is { Count: > 0 } chosen ? new RuleSelection(chosen) : RuleSelection.None;

    /// <summary>The row's scope table. A scope of another shape, a key other than paths or commands, or an entry that is not a non-empty string is an error: read as no scope, the rule would quietly apply to every task.</summary>
    private static Dictionary<string, object>? Scope(Dictionary<string, object> row, string id)
    {
        if (!row.TryGetValue("scope", out var raw))
            return null;
        if (raw is not Dictionary<string, object> scope)
            throw new FormatException($"rules file: rule '{id}': scope must be a table with paths and commands.");
        foreach (var (key, value) in scope)
            if (key is not ("paths" or "commands") || value is not List<object> list || list.Any(e => e is not string { Length: > 0 }))
                throw new FormatException($"rules file: rule '{id}': scope.{key} must be a list of non-empty strings (paths or commands).");
        return scope;
    }

    private static string? Text(Dictionary<string, object> row, string key) =>
        row.TryGetValue(key, out var v) && v is string { Length: > 0 } s && !string.IsNullOrWhiteSpace(s) ? s : null;

    private static List<string> Strings(Dictionary<string, object>? table, string key) =>
        table is not null && table.TryGetValue(key, out var v) && v is List<object> items ? [.. items.OfType<string>().Where(s => s.Length > 0)] : [];
}
