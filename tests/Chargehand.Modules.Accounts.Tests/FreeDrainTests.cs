using Chargehand.Modules.Accounts.Api;

namespace Chargehand.Modules.Accounts.Tests;

/// <summary>ADR 0104: every eligible free model before paid, a reason on every paid call, a cap on output, one ledger row per call.</summary>
public sealed class FreeDrainTests : IDisposable
{
    private readonly TempDir _root = new();

    public void Dispose() => _root.Dispose();

    private string Dir(params string[] parts) => Directory.CreateDirectory(Path.Combine([_root.Path, .. parts])).FullName;

    private const string List = """
        [[model]]
        id = "zen/alpha-free"
        tier = "private"
        tasks = { ask = "ok" }

        [[model]]
        id = "zen/beta-free"
        tier = "private"
        tasks = { ask = "good", review = "no" }

        [[model]]
        id = "zen/open-free"
        tier = "public"
        tasks = { ask = "good" }
        """;

    private static readonly FreeModelCatalog Catalog = FreeModelCatalog.Parse(List);
    private static readonly FreeFirstSettings Settings = new("/config/free-models.toml", null, ["zen"]);
    private static readonly HashSet<string> None = [];

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Seen(RepositoryVisibility answer) : IRepositoryVisibility
    {
        public Task<RepositoryVisibility> LookupAsync(string forge, CancellationToken ct) => Task.FromResult(answer);
    }

    private Task<FreeOffer> Offer(FreeTask task, IReadOnlySet<string> tried, IReadOnlySet<string>? cooling = null, string? path = null, RepositoryVisibility seen = RepositoryVisibility.Private) =>
        FreeRoute.OfferAsync(Catalog, Settings, new Seen(seen), path ?? Dir("app"), "o/r", task, tried, CancellationToken.None, null, cooling);

    [Fact]
    public async Task A_cooling_model_is_skipped_and_the_rest_come_good_before_ok()
    {
        var offer = await Offer(FreeTask.Ask, None, new HashSet<string> { "zen/beta-free" });

        Assert.Equal(["zen/alpha-free"], offer.Models);
        Assert.Null(offer.PaidReason);
    }

    [Fact]
    public async Task Every_eligible_model_cooling_allows_paid_as_all_exhausted()
    {
        var offer = await Offer(FreeTask.Ask, None, new HashSet<string> { "zen/alpha-free", "zen/beta-free" });

        Assert.Empty(offer.Models);
        Assert.Equal(PaidReasons.AllExhausted, offer.PaidReason);
    }

    [Fact]
    public async Task Every_eligible_model_failed_this_run_allows_paid_as_free_failed()
    {
        var offer = await Offer(FreeTask.Ask, new HashSet<string> { "zen/alpha-free", "zen/beta-free" });

        Assert.Equal(PaidReasons.FreeFailed, offer.PaidReason);
    }

    [Fact]
    public async Task A_class_no_model_is_graded_for_allows_paid_as_grade_no()
    {
        Assert.Equal(PaidReasons.GradeNo, (await Offer(FreeTask.Review, None)).PaidReason);
    }

    [Theory]
    [InlineData("work")]
    [InlineData(".devbox")]
    public async Task Employer_work_is_fenced_off_with_its_reason(string segment)
    {
        var offer = await Offer(FreeTask.Ask, None, path: Dir(segment, "client", "app"));

        Assert.Empty(offer.Models);
        Assert.Equal(PaidReasons.WorkFence, offer.PaidReason);
    }

    [Fact]
    public async Task A_private_repository_is_offered_only_private_tier_models()
    {
        Assert.DoesNotContain("zen/open-free", (await Offer(FreeTask.Ask, None)).Models);
        Assert.Contains("zen/open-free", (await Offer(FreeTask.Ask, None, seen: RepositoryVisibility.Public)).Models);
    }

    [Fact]
    public async Task An_edit_class_has_no_free_task()
    {
        Assert.Equal(PaidReasons.NoFreeTask, (await Offer(FreeTask.Edit, None)).PaidReason);
    }

    [Fact]
    public void A_cooldown_lasts_its_span_then_the_model_is_back()
    {
        var clock = new Clock();
        var cooldown = new FreeCooldown(TimeSpan.FromMinutes(10), clock);
        cooldown.Cool("zen/alpha-free");

        Assert.Contains("zen/alpha-free", cooldown.Cooling());
        clock.Now += TimeSpan.FromMinutes(11);
        Assert.Empty(cooldown.Cooling());
    }

    [Fact]
    public void The_brief_asks_for_the_smallest_answer_and_a_configured_cap_wins_over_the_default()
    {
        Assert.Contains("at most 500 tokens", FreeBrief.Text(Settings, FreeTask.Mechanical), StringComparison.Ordinal);
        var tuned = Settings with { MaxOutputTokens = new Dictionary<string, int> { ["mechanical"] = 120 } };
        Assert.Equal(120, FreeBrief.MaxOutputTokens(tuned, FreeTask.Mechanical));
        Assert.Contains("Do not restate the input", FreeBrief.Text(tuned, FreeTask.Mechanical), StringComparison.Ordinal);
        Assert.Empty(tuned.Problems());
        Assert.NotEmpty((Settings with { MaxOutputTokens = new Dictionary<string, int> { ["dream"] = 5 } }).Problems());
    }

    [Fact]
    public void The_ledger_refuses_a_call_with_no_consumer_and_a_paid_call_with_no_reason()
    {
        using var dir = new TempDir();
        var ledger = new CallLedger(Path.Combine(dir.Path, "calls.jsonl"));

        Assert.Throws<ArgumentException>(() => ledger.Append(new CallRow("c1", " ", "build", "p/m", true, "first-try", 1, 1)));
        Assert.Throws<ArgumentException>(() => ledger.Append(new CallRow("c1", "run1", "build", "p/m", false, "because", 1, 1)));
        Assert.Throws<ArgumentException>(() => ledger.Append(new CallRow("c1", "run1", "build", "p/m", true, "fallback", 1, 1, "done")));
        Assert.False(File.Exists(Path.Combine(dir.Path, "calls.jsonl")));
    }

    [Fact]
    public void The_ledger_appends_one_json_line_per_call_in_the_workspace_shape()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "sub", "calls.jsonl");
        var ledger = new CallLedger(path);

        ledger.Append(new CallRow("c1", "run1", "research", "free/pool/model-x", true, "first-try", 120, 30, "used"));
        ledger.Append(new CallRow("c2", "run1", "research", "p/big", false, "stated:why", 10, 5));

        var lines = File.ReadAllLines(path);
        Assert.Equal(2, lines.Length);
        using var first = System.Text.Json.JsonDocument.Parse(lines[0]);
        var r = first.RootElement;
        Assert.Equal(["t", "call", "consumer", "asker", "class", "model", "provider", "kind", "reason", "tokens_in", "tokens_out", "outcome"], r.EnumerateObject().Select(p => p.Name));
        Assert.Equal("free/pool", r.GetProperty("provider").GetString());
        Assert.Equal("free", r.GetProperty("kind").GetString());
        Assert.Equal("pending", System.Text.Json.JsonDocument.Parse(lines[1]).RootElement.GetProperty("outcome").GetString());
    }

    [Fact]
    public void Without_a_ledger_file_nothing_is_written_but_the_rules_still_hold()
    {
        var ledger = new CallLedger(null);

        ledger.Append(new CallRow("c1", "run1", "build", "p/m", true, "first-try", 1, 1));
        Assert.Throws<ArgumentException>(() => ledger.Append(new CallRow("c1", "", "build", "p/m", true, "first-try", 1, 1)));
    }
}
