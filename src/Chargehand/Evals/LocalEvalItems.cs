using System.Text.Json;
using Chargehand.Contracts;

namespace Chargehand.Evals;

/// <summary>
/// Eval items kept in the repository, one JSON line per <see cref="EvalItem"/> in <c>evals/items/&lt;dataset&gt;.jsonl</c>.
/// The gate reads these first, so it runs where no Langfuse exists. Only synthetic items belong here: real tasks stay private.
/// </summary>
public static class LocalEvalItems
{
    /// <summary>The dataset's items sorted by id, or null when the repository holds no file for it.</summary>
    public static IReadOnlyList<EvalItem>? Read(string evalsDir, string dataset)
    {
        var path = Path.Combine(evalsDir, "items", dataset + ".jsonl");
        if (!File.Exists(path))
            return null;
        return [.. File.ReadLines(path)
            .Where(l => l.Trim().Length > 0)
            .Select(l => JsonSerializer.Deserialize<EvalItem>(l, ContractJson.Options)!)
            .OrderBy(i => i.Id, StringComparer.Ordinal)];
    }
}
