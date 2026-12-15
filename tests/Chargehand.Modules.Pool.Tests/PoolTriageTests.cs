using Chargehand.Modules.Pool.Api;
using Xunit;

namespace Chargehand.Modules.Pool.Tests;

public sealed class PoolTriageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static PoolItem Queued(string key, string area, string title, int hoursAgo, string repository = "owner/app", string? reason = null, PoolStatus status = PoolStatus.Queued) =>
        new(key, "sweep", repository, area, title, "body", 0, null, Now.AddHours(-hoursAgo), status, null, reason, null, null);

    [Fact]
    public void Queued_items_group_by_repository_and_area_stem_with_count_oldest_age_and_repeated_titles()
    {
        var report = PoolTriage.Build(
        [
            Queued("a", "issue-1", "Fix the thing", 5),
            Queued("b", "issue-2", "fix the thing ", 9),
            Queued("c", "issue-3", "Other", 1),
            Queued("d", "docs", "Write docs", 2),
            Queued("e", "issue-4", "Elsewhere", 3, repository: "owner/infra"),
            Queued("f", "issue-5", "Finished", 7, status: PoolStatus.Done),
        ], Now);

        Assert.Equal(5, report.Queued);
        var issues = report.Groups.Single(g => g is { Repository: "owner/app", Area: "issue" });
        Assert.Equal(3, issues.Count);
        Assert.Equal(TimeSpan.FromHours(9), issues.OldestAge);
        Assert.Equal(Now.AddHours(-9), issues.Oldest);
        var duplicate = Assert.Single(issues.Duplicates);
        Assert.Equal(2, duplicate.Count);
        Assert.Equal(("owner/app", "issue"), (report.Groups[0].Repository, report.Groups[0].Area));
        Assert.Contains(report.Groups, g => g is { Repository: "owner/app", Area: "docs", Count: 1 });
        Assert.Contains(report.Groups, g => g is { Repository: "owner/infra", Area: "issue", Count: 1 });
        Assert.Equal(5, report.Groups.Sum(g => g.Count));
    }

    [Fact]
    public void Holds_count_the_queued_items_each_check_marked()
    {
        var report = PoolTriage.Build([Queued("a", "issue-1", "A", 1, reason: "window"), Queued("b", "issue-2", "B", 1, reason: "window"), Queued("c", "docs", "C", 1, reason: "capacity"), Queued("d", "docs", "D", 1)], Now);

        Assert.Equal([new TriageHold("window", 2), new TriageHold("capacity", 1)], report.Holds);
    }

    [Fact]
    public void An_empty_queue_has_no_groups_and_no_holds()
    {
        var report = PoolTriage.Build([], Now);

        Assert.Equal(0, report.Queued);
        Assert.Empty(report.Groups);
        Assert.Empty(report.Holds);
    }
}
