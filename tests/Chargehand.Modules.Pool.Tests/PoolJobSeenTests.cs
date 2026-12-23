using Chargehand.Modules.Pool.Api;
using Microsoft.Data.Sqlite;

namespace Chargehand.Modules.Pool.Tests;

/// <summary>"Seen" and the result card (ADR 0113): a landed job is done only when its result was seen working at the version that carries it, and a card never invents a fact.</summary>
public class PoolJobSeenTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly string Digest = "sha256:" + new string('a', 64);

    private static async Task<string> LandedAsync(PoolKit kit, string title = "one")
    {
        var ask = (await kit.Pool.EnqueueAsync(new EnqueueRequest("owner/repo", "docs", title, "body"), None)).Item!;
        await kit.Pool.TickAsync(None);
        await kit.Pool.DoneAsync([ask.Item.Key], null, None);
        Assert.Null(await kit.Pool.LinkJobAsync(ask.Job!, new JobLink(JobLink.Proof, Digest), None));
        Assert.Null(await kit.Pool.LinkJobAsync(ask.Job!, new JobLink(JobLink.Landing, "landing-" + ask.Job), None));
        return ask.Job!;
    }

    private static JobCheck Command(string version, int exit = 0) => new("the page answers", version) { Command = "curl -f https://example.com", ExitCode = exit };

    private static Task<PoolRefusal?> VersionAsync(PoolKit kit, string id, string version) => kit.Pool.RecordFactsAsync(id, [new JobFact(JobFact.Version, version)], None);

    private static async Task<JobState> StateAsync(PoolKit kit, string id) => (await kit.Pool.JobAsync(id, None))!.State;

    [Fact]
    public async Task Landed_without_evidence_is_not_seen()
    {
        using var kit = new PoolKit();
        var id = await LandedAsync(kit);
        Assert.Null(await VersionAsync(kit, id, "v1"));

        Assert.Equal(JobState.Landed, await StateAsync(kit, id));
        Assert.Equal("landed, not seen", JobMachine.Label(await StateAsync(kit, id)));
    }

    [Fact]
    public async Task A_passing_check_of_the_jobs_version_makes_it_seen()
    {
        using var kit = new PoolKit();
        var id = await LandedAsync(kit);
        await VersionAsync(kit, id, "v1");

        Assert.Null(await kit.Pool.RecordCheckAsync(id, Command("v1"), None));

        var job = (await kit.Pool.JobAsync(id, None))!;
        Assert.Equal(JobState.Seen, job.State);
        var check = Assert.Single(job.Checks);
        Assert.Equal(("the page answers", "v1", 0, true, kit.Time.GetUtcNow()), (check.What, check.LiveVersion, check.ExitCode, check.Ok, check.At));
    }

    [Fact]
    public async Task Evidence_for_another_version_does_not_count()
    {
        using var kit = new PoolKit();
        var id = await LandedAsync(kit);

        // No version is recorded yet, so no evidence can be about it.
        await kit.Pool.RecordCheckAsync(id, Command("v1"), None);
        Assert.Equal(JobState.Landed, await StateAsync(kit, id));

        await VersionAsync(kit, id, "v2");
        Assert.Equal(JobState.Landed, await StateAsync(kit, id));

        await kit.Pool.RecordCheckAsync(id, Command("v2"), None);
        Assert.Equal(JobState.Seen, await StateAsync(kit, id));

        await VersionAsync(kit, id, "v3");
        Assert.Equal(JobState.Landed, await StateAsync(kit, id));
    }

    [Theory]
    [InlineData("v1")]
    [InlineData("v2")]
    public async Task A_later_failed_check_reopens_and_a_later_pass_closes_again(string failedAt)
    {
        using var kit = new PoolKit();
        var id = await LandedAsync(kit);
        await VersionAsync(kit, id, "v1");
        await kit.Pool.RecordCheckAsync(id, Command("v1"), None);

        await kit.Pool.RecordCheckAsync(id, Command(failedAt, exit: 1), None);
        Assert.Equal(JobState.Landed, await StateAsync(kit, id));

        await kit.Pool.RecordCheckAsync(id, Command("v1"), None);
        Assert.Equal(JobState.Seen, await StateAsync(kit, id));
    }

    [Fact]
    public async Task A_check_does_not_make_an_unlanded_job_seen()
    {
        using var kit = new PoolKit();
        var ask = (await kit.Pool.EnqueueAsync(new EnqueueRequest("owner/repo", "docs", "one", "body"), None)).Item!;
        await VersionAsync(kit, ask.Job!, "v1");
        await kit.Pool.RecordCheckAsync(ask.Job!, Command("v1"), None);

        Assert.Equal(JobState.Queued, await StateAsync(kit, ask.Job!));
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(204, true)]
    [InlineData(302, false)]
    [InlineData(503, false)]
    public void A_url_check_passes_on_a_2xx_status(int status, bool ok) =>
        Assert.Equal(ok, new JobCheck("w", "v1") { Url = "https://example.com", Status = status }.Ok);

    public static TheoryData<JobCheck> BadChecks() =>
    [
        new JobCheck("w", "v1"),
        new JobCheck("", "v1") { Command = "true", ExitCode = 0 },
        new JobCheck("w", "") { Command = "true", ExitCode = 0 },
        new JobCheck("w", "v1") { Command = "true" },
        new JobCheck("w", "v1") { Url = "https://example.com" },
        new JobCheck("w", "v1") { Url = "file:///etc/hosts", Status = 200 },
        new JobCheck("w", "v1") { Url = "https://u:p@example.com", Status = 200 },
        new JobCheck("w", "v1") { Picture = "shots/a.png" },
        new JobCheck("w", "v1") { Command = "true", ExitCode = 1, Passed = true },
        new JobCheck("w", "v1") { Command = "true", ExitCode = 0, Picture = "a.png", Passed = true },
        new JobCheck("w", "v1") { Command = "true", ExitCode = 0, Status = 200 },
    ];

    [Theory]
    [MemberData(nameof(BadChecks))]
    public async Task A_check_without_one_whole_way_of_looking_is_refused(JobCheck check)
    {
        using var kit = new PoolKit();
        var id = await LandedAsync(kit);

        Assert.Equal("invalid", (await kit.Pool.RecordCheckAsync(id, check, None))?.Code);
        Assert.Empty((await kit.Pool.JobAsync(id, None))!.Checks);
    }

    [Fact]
    public async Task A_credential_or_an_unknown_job_is_refused()
    {
        using var kit = new PoolKit();
        var id = await LandedAsync(kit);
        var secret = "ghp_" + string.Concat(Enumerable.Repeat("a1B2c3", 6));

        Assert.Equal("secret", (await kit.Pool.RecordCheckAsync(id, new JobCheck("w", "v1") { Command = "x " + secret, ExitCode = 0 }, None))?.Code);
        Assert.Equal("secret", (await kit.Pool.RecordFactsAsync(id, [new JobFact(JobFact.Gives, secret)], None))?.Code);
        Assert.Equal("secret", (await kit.Pool.EnqueueAsync(new EnqueueRequest("owner/repo", "docs", "t", "b") { AskWords = secret }, None)).Refusal?.Code);
        Assert.Equal("unknown_job", (await kit.Pool.RecordCheckAsync("job-none", Command("v1"), None))?.Code);
        Assert.Equal("unknown_job", (await VersionAsync(kit, "job-none", "v1"))?.Code);
        Assert.Equal("invalid", (await kit.Pool.RecordFactsAsync(id, [new JobFact(JobFact.See, "not a link")], None))?.Code);
        Assert.Equal("invalid", (await kit.Pool.RecordFactsAsync(id, [new JobFact("state", "seen")], None))?.Code);
    }

    [Fact]
    public async Task A_card_with_missing_facts_says_unknown()
    {
        using var kit = new PoolKit();
        var ask = (await kit.Pool.EnqueueAsync(new EnqueueRequest("owner/repo", "docs", "Fix it", "body"), None)).Item!;
        await kit.Pool.TickAsync(None);
        await kit.Pool.DoneAsync([ask.Item.Key], null, None);

        var card = JobCard.Of((await kit.Pool.JobAsync(ask.Job!, None))!);

        Assert.Equal(["unknown", "unknown", "unknown", "unknown", "unknown", "unknown"], new[] { card.Ask, card.Changed, card.Gives, card.See, card.Test, card.Seen });
        Assert.Contains(card.Open, o => o.Contains("no proof", StringComparison.Ordinal));
        Assert.Contains("Gives: unknown", card.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_card_shows_the_recorded_facts()
    {
        using var kit = new PoolKit();
        var ask = (await kit.Pool.EnqueueAsync(new EnqueueRequest("owner/repo", "docs", "Fix it", "body", PullRequest: 8) { AskWords = "make the parser\nstop crashing" }, None)).Item!;
        await kit.Pool.TickAsync(None);
        await kit.Pool.DoneAsync([ask.Item.Key], null, None);
        await kit.Pool.LinkJobAsync(ask.Job!, new JobLink(JobLink.Proof, Digest), None);
        await kit.Pool.LinkJobAsync(ask.Job!, new JobLink(JobLink.Landing, "landing-1"), None);
        await kit.Pool.RecordFactsAsync(ask.Job!, [new JobFact(JobFact.Version, "v1"), new JobFact(JobFact.Gives, "no more crashes"), new JobFact(JobFact.OpenPoint, "docs")], None);
        await kit.Pool.RecordCheckAsync(ask.Job!, new JobCheck("health answers", "v1") { Url = "https://example.com/health", Status = 200 }, None);

        var card = JobCard.Of((await kit.Pool.JobAsync(ask.Job!, None))!);

        Assert.Equal(JobState.Seen, card.State);
        Assert.Equal("make the parser\nstop crashing", card.Ask);
        Assert.Equal("pull request owner/repo#8", card.Changed);
        Assert.Equal("no more crashes", card.Gives);
        Assert.Equal("https://example.com/health", card.See);
        Assert.Contains(Digest, card.Test, StringComparison.Ordinal);
        Assert.Contains("HTTP 200", card.Seen, StringComparison.Ordinal);
        Assert.Equal(["docs"], card.Open);
        Assert.Contains("Ask: make the parser\n  stop crashing\n", card.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Asks_are_listed_newest_first_and_cards_cover_ended_work_latest_change_first()
    {
        using var kit = new PoolKit();
        var first = await LandedAsync(kit, "first");
        kit.Time.Advance(TimeSpan.FromSeconds(1));
        var second = await LandedAsync(kit, "second");
        kit.Time.Advance(TimeSpan.FromSeconds(1));
        var open = (await kit.Pool.EnqueueAsync(new EnqueueRequest("owner/repo", "docs", "open", "body"), None)).Item!.Job!;
        kit.Time.Advance(TimeSpan.FromSeconds(1));
        await VersionAsync(kit, first, "v1");
        await kit.Pool.RecordCheckAsync(first, Command("v1"), None);

        var all = await kit.Pool.JobsAsync(10, null, None);
        Assert.Equal([(open, JobState.Queued), (second, JobState.Landed), (first, JobState.Seen)], all!.Select(j => (j.Id, j.State)));
        Assert.Equal([second], (await kit.Pool.JobsAsync(1, open, None))!.Select(j => j.Id));
        Assert.Null(await kit.Pool.JobsAsync(1, "job-none", None));
        Assert.Equal([first, second], (await kit.Pool.EndedJobsAsync(10, None)).Select(j => j.Id));
    }

    [Fact]
    public async Task A_record_written_by_the_current_release_still_opens_and_the_store_stays_readable_by_an_older_build()
    {
        using var kit = new PoolKit();
        var id = await LandedAsync(kit);
        // The released layout: the same version, without the two tables of records.
        Execute(kit, "DROP TABLE job_facts; DROP TABLE job_checks;");

        kit.Reopen();

        var job = (await kit.Pool.JobAsync(id, None))!;
        Assert.Equal((JobState.Landed, 0), (job.State, job.Checks.Count));
        Assert.Equal("unknown", JobCard.Of(job).Gives);
        await VersionAsync(kit, id, "v1");
        await kit.Pool.RecordCheckAsync(id, Command("v1"), None);
        Assert.Equal(JobState.Seen, await StateAsync(kit, id));
        // An older build parses the stored state and the journal, and knows neither "seen" nor a newer version.
        Assert.Equal("landed", Scalar(kit, "SELECT state FROM jobs;"));
        Assert.Equal(0L, Scalar(kit, "SELECT COUNT(*) FROM job_events WHERE to_state = 'seen';"));
        Assert.Equal(7L, Scalar(kit, "PRAGMA user_version;"));
    }

    private static object? Scalar(PoolKit kit, string sql)
    {
        using var raw = new SqliteConnection($"Data Source={kit.DbPath};Pooling=False");
        raw.Open();
        using var cmd = raw.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private static void Execute(PoolKit kit, string sql) => Scalar(kit, sql);
}
