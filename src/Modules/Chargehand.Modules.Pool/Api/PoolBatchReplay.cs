using System.Globalization;
using System.Text;

namespace Chargehand.Modules.Pool.Api;

/// <param name="Workers">Workers in the group.</param>
/// <param name="Items">Items those workers finished.</param>
/// <param name="Tokens">Their total reported tokens.</param>
public sealed record PoolBatchRow(int Workers, int Items, long Tokens)
{
    /// <summary>Null when no item finished in the group.</summary>
    public double? TokensPerItem => Items == 0 ? null : (double)Tokens / Items;
}

/// <param name="Batch">Workers that finished more than one item in their scope, in one context.</param>
/// <param name="Fresh">Workers that finished exactly one, the measurement a scope batch is weighed against (ADR 0099, "Measured").</param>
public sealed record PoolBatchReport(PoolBatchRow Batch, PoolBatchRow Fresh);

/// <summary>Tokens per item, a scope batch against one fresh context per item, over the pool's own recorded workers (ADR 0099, "Measured": the
/// number the worker ceiling moves on, not opinion). Pure: the same workers and items give the same report.</summary>
public static class PoolBatchReplay
{
    public static PoolBatchReport Build(IReadOnlyList<PoolWorker> workers, IReadOnlyList<PoolItem> items)
    {
        var doneByWorker = items.Where(i => i.Status == PoolStatus.Done && i.Worker is not null)
            .GroupBy(i => i.Worker!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var batch = workers.Where(w => doneByWorker.GetValueOrDefault(w.Id) > 1).ToList();
        var fresh = workers.Where(w => doneByWorker.GetValueOrDefault(w.Id) == 1).ToList();
        return new PoolBatchReport(Row(batch, doneByWorker), Row(fresh, doneByWorker));
    }

    private static PoolBatchRow Row(IReadOnlyList<PoolWorker> workers, IReadOnlyDictionary<string, int> doneByWorker) =>
        new(workers.Count, workers.Sum(w => doneByWorker.GetValueOrDefault(w.Id)), workers.Sum(w => w.Tokens));

    public static string Render(PoolBatchReport report)
    {
        var text = new StringBuilder();
        text.Append("Pool replay: tokens per item, a scope batch against one fresh context per item (ADR 0099).\n\n");
        text.Append("| group | workers | items | tokens | tokens per item |\n|---|---|---|---|---|\n");
        Line(text, "batch", report.Batch);
        Line(text, "fresh", report.Fresh);
        return text.ToString();
    }

    private static void Line(StringBuilder text, string label, PoolBatchRow row) =>
        text.Append(CultureInfo.InvariantCulture, $"| {label} | {row.Workers} | {row.Items} | {row.Tokens} | {(row.TokensPerItem is { } x ? x.ToString("0.#", CultureInfo.InvariantCulture) : "n/a")} |\n");
}
