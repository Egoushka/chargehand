using Chargehand.Evals;

namespace Chargehand.Tests;

/// <summary>The gate reads eval items from the repository first, so it runs where Langfuse is gone (issue #1323).</summary>
public sealed class LocalEvalItemsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("evals-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private const string Line = """{"id":"{ID}","request":{"contract_version":"request/v1","text":"Where is X?","context":{"interactive":false,"preset":"review"}},"expected":{"reference_files":["src/x.cs"]}}""";

    [Fact]
    public void A_dataset_without_a_file_is_null_so_the_caller_can_fall_back()
    {
        Assert.Null(LocalEvalItems.Read(_dir, "chargehand-review-worker"));
    }

    [Fact]
    public void A_dataset_file_gives_its_items_sorted_by_id_and_skips_blank_lines()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "items"));
        File.WriteAllText(Path.Combine(_dir, "items", "chargehand-review-worker.jsonl"),
            Line.Replace("{ID}", "b", StringComparison.Ordinal) + "\n\n" + Line.Replace("{ID}", "a", StringComparison.Ordinal) + "\n");

        var items = LocalEvalItems.Read(_dir, "chargehand-review-worker");

        Assert.Equal(["a", "b"], items!.Select(i => i.Id));
    }
}
