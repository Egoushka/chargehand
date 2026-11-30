using System.Globalization;
using System.Text;
using Chargehand.Contracts;
using Chargehand.Modules.Intake.Api;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Automation;

/// <summary>Reviews every open, non-draft pull request of the watched repositories (ADR 0051), once per head commit: the head is fetched into the server's checkout (a read-only one: into the repository's managed clone), a read-only run of the
/// <c>review</c> preset gets the diff, and when it ends one comment carries the findings. The commit is recorded in <see cref="IntakeState.Reviewed"/> after the run starts, and the comment's hidden
/// marker names the commit, so neither a restart nor a lost state file reviews or comments twice.</summary>
internal sealed class PullReviews(AutomationGitHub settings, IIntakeHost host, IRunLog log, IntakeState state, TimeProvider time, Action<string> warn)
{
    public const string Preset = "review";
    public const int MaxDiff = 60000;
    public const int MaxFindings = 20;
    private const int MaxSummary = 1000;
    private const int MaxFinding = 1500;
    private const int MaxLocator = 120;

    private readonly HashSet<string> _stale = [];
    private readonly HashSet<string> _requested = new(StringComparer.OrdinalIgnoreCase);

    public static string MarkerFor(string sha) => $"<!-- chargehand-review {sha} -->";

    /// <summary>In the review comment of a completed run with no blocking finding: what lets the integrator merge that head. Read only from the App's own comments.</summary>
    public static string CleanMarkerFor(string sha) => $"<!-- chargehand-review-clean {sha} -->";

    /// <summary>Whether an App comment is the review comment that cleared <paramref name="sha"/>: it starts with the review's own header, so model text quoted deeper in another comment never counts.</summary>
    /// <summary>Whether a quiet review cleared <paramref name="sha"/> of this pull request; kept in the intake state, which only this server writes.</summary>
    public bool IsCleared(string repository, int number, string sha) => state.Cleared.Contains(Key(repository, number, sha));

    public static bool IsCleanComment(string body, string sha) => body.StartsWith($"{MarkerFor(sha)}\n{CleanMarkerFor(sha)}", StringComparison.Ordinal);

    /// <summary>The name a review round shows for chargehand's own review: no <c>@</c>, which would ping an account and equal the mention.</summary>
    public const string ReviewAuthor = "chargehand's own review";

    private static string Short(string sha) => sha[..Math.Min(sha.Length, 7)];

    private static string Key(string repository, int number, string sha) => $"{repository}#{number.ToString(CultureInfo.InvariantCulture)}@{sha}";

    private static string Asked(string repository, int number) => $"{repository}#{number.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>An allowed author asked for a review of this pull request (<c>@chargehand review</c>): its current head is reviewed on a coming poll even with <c>review_pulls</c> off, a draft or a bot's pull request
    /// included. The request is kept in memory only: a restart before the review starts drops it.</summary>
    public void Request(string repository, int number) => _requested.Add(Asked(repository, number));

    /// <summary>How long no review is tried after the server refused one.</summary>
    internal static readonly TimeSpan RefusalHold = TimeSpan.FromMinutes(10);

    private DateTimeOffset _refusedUntil;

    public bool HasRequests(string repository) => _requested.Any(r => r.StartsWith(repository + "#", StringComparison.OrdinalIgnoreCase));

    /// <summary>Starts a review for each pull request whose head commit has none (<paramref name="all"/> off: only for the requested ones). No free slot or a busy server leaves the rest for a later poll. A repository the
    /// owner left out of reviews (<paramref name="policy"/>) is skipped, and its pull requests are reviewed once it is put back.</summary>
    public async Task StartAsync(string name, AutomationRepository repository, CheckoutSources checkouts, IBatchStarter starter, IntakeSources policy, bool all, CancellationToken ct)
    {
        if (!policy.ReviewsOn(name) || time.GetUtcNow() < _refusedUntil)
            return;
        var pulls = await host.OpenPullsAsync(name, ct);
        // A request for a pull request that is no longer open is dropped.
        _requested.RemoveWhere(r => r.StartsWith(name + "#", StringComparison.OrdinalIgnoreCase) && !pulls.Any(p => Asked(name, p.Number).Equals(r, StringComparison.OrdinalIgnoreCase)));
        foreach (var pull in pulls)
        {
            var asked = _requested.Contains(Asked(name, pull.Number));
            if (!asked && (!all || pull.Draft || !Trusted(pull.Author)))
                continue;
            if (pull.HeadSha.Length < 7 || state.Reviewed.Contains(Key(name, pull.Number, pull.HeadSha)))
            {
                _requested.Remove(Asked(name, pull.Number));
                continue;
            }
            if (Full(policy))
                return;
            try
            {
                if (!await TryStartAsync(name, repository, pull, checkouts, starter, policy, ct))
                    return;
                if (state.Reviewed.Contains(Key(name, pull.Number, pull.HeadSha)))
                    _requested.Remove(Asked(name, pull.Number));
            }
            catch (IntakeException e)
            {
                warn($"intake: {name}#{pull.Number}: review not started: {e.Message}");
                if (!await StillOpenAsync(name, pull.Number, ct))
                {
                    // Merged or closed since the listing: its head ref is gone, and asking again would fail the same way.
                    _requested.Remove(Asked(name, pull.Number));
                    Settle(Key(name, pull.Number, pull.HeadSha));
                }
            }
        }
    }

    /// <summary>Automatic review covers an allowed author's pull requests and the App's own; anyone else's is reviewed only when an allowed author asks.</summary>
    private bool Trusted(string author) =>
        settings.AllowedAuthors?.Contains(author, StringComparer.OrdinalIgnoreCase) == true || settings.AppLogin is { Length: > 0 } app && app.Equals(author, StringComparison.OrdinalIgnoreCase);

    /// <summary>False when the server refused the run: the rest wait for the next poll.</summary>
    private async Task<bool> TryStartAsync(string name, AutomationRepository repository, ReviewablePull pull, CheckoutSources checkouts, IBatchStarter starter, IntakeSources policy, CancellationToken ct)
    {
        var key = Key(name, pull.Number, pull.HeadSha);
        if (await HasCommentAsync(name, pull.Number, pull.HeadSha, ct))
        {
            Settle(key);
            return true;
        }
        var source = await checkouts.PullHeadAsync(name, repository.Path, pull.Number, pull.HeadSha, ct);
        if (source.Commit != pull.HeadSha)
        {
            // A push between the listing and the fetch, or a ref a host job has not brought up yet: the next poll tries again, and the line is written once per head.
            if (_stale.Add(key))
                warn($"intake: {name}#{pull.Number}: review waits: the checkout has {Short(source.Commit)} for the head, GitHub lists {Short(pull.HeadSha)}");
            return true;
        }
        string diff;
        try
        {
            diff = await host.PullDiffAsync(name, pull.Number, ct);
        }
        catch (IntakeException e) when (e.Status is 406 or 422)
        {
            // GitHub does not render a diff this large; asking again would not change that.
            warn($"intake: {name}#{pull.Number}: not reviewed, GitHub would not render its diff: {e.Message}");
            Settle(key);
            return true;
        }
        var budget = policy.ReviewBudgetUsd;
        var request = new RunRequest("request/v1", $"Review pull request {name}#{pull.Number.ToString(CultureInfo.InvariantCulture)}.", new RequestContext(false, Preset, BudgetUsd: budget, Repository: source),
            [new CallerInput("goal", "goal", IntakeGoal.Pull(pull.Title, pull.Body)), new CallerInput("diff", "diff", Cut(diff)), new CallerInput("tests", "test-output", "not run by chargehand; see the pull request's checks")]);
        var started = await starter.StartAsync(request, budget is not null, ct);
        if (started.RunId is not { } run)
        {
            warn($"intake: {name}#{pull.Number}: the server did not start the review: {started.Refusal}");
            // A refusal (a spent daily cap, say) holds for every repository: asking again each poll re-listed the pull requests, their comments and diffs and fetched their heads, for the same answer.
            _refusedUntil = time.GetUtcNow() + RefusalHold;
            return false;
        }
        var now = time.GetUtcNow();
        state.Reviews.Add(new PullReview(name, pull.Number, pull.HeadSha, run, now, diff.Length > MaxDiff));
        Settle(key);
        return true;
    }

    private async Task<bool> StillOpenAsync(string name, int number, CancellationToken ct)
    {
        try
        {
            return (await host.GetPullAsync(name, number, ct)).Open;
        }
        catch (IntakeException)
        {
            return true;
        }
    }

    private void Settle(string key)
    {
        state.Reviewed.Add(key);
        state.Save(time.GetUtcNow());
    }

    /// <summary>As many batches and reviews run as <c>max_concurrent</c> allows. Spend is bounded by the account a review is admitted as (ADR 0076).</summary>
    private bool Full(IntakeSources policy) => policy.Paused || state.Tasks.Count(t => t.Phase == IntakePhase.Running) + state.Reviews.Count >= (policy.MaxConcurrent ?? settings.MaxConcurrent);

    private static string Cut(string diff) => diff.Length <= MaxDiff ? diff : diff[..MaxDiff] + $"\n[diff truncated at {MaxDiff.ToString(CultureInfo.InvariantCulture)} characters]";

    /// <summary>Only the App's own comments count when its login is known: anyone can post the marker on a public repository, and that would stop the review.</summary>
    private async Task<bool> HasCommentAsync(string repository, int number, string sha, CancellationToken ct) =>
        (settings.AppLogin is { Length: > 0 } app ? await host.CommentBodiesByAsync(repository, number, app, ct) : await host.CommentBodiesAsync(repository, number, ct))
        .Any(b => b.Contains(MarkerFor(sha), StringComparison.Ordinal));

    /// <summary>Comments the findings of the reviews that ended. A review whose server stopped without a result is dropped and its commit becomes reviewable again.</summary>
    /// <param name="onBlocking">Called with the round the blocking findings start, as chargehand's own comment (not an allowed author's).</param>
    public async Task ReportEndedAsync(Func<PendingReview, CancellationToken, Task> onBlocking, CancellationToken ct)
    {
        foreach (var review in state.Reviews.ToList())
        {
            try
            {
                var entry = await log.ReadAsync(review.RunId, ct);
                if (entry.Run is { } run)
                    await PostAsync(review, run.Result, onBlocking, ct);
                else if (time.GetUtcNow() - review.Started > GitHubIntake.LostAfter && (entry.Start is null || !entry.Start.OwnerAlive()))
                {
                    state.Reviews.Remove(review);
                    state.Reviewed.Remove(Key(review.Repository, review.Pull, review.Sha));
                    state.Save(time.GetUtcNow());
                }
            }
            catch (IntakeException e)
            {
                warn($"intake: {review.Repository}#{review.Pull}: {e.Message}");
            }
        }
    }

    private async Task PostAsync(PullReview review, ResultContract result, Func<PendingReview, CancellationToken, Task> onBlocking, CancellationToken ct)
    {
        var quiet = !settings.ReviewComments;
        var clean = result.Status == ResultStatus.Completed && ReviewVerdict.IsClean(result.Claims, settings.ReviewBlockConfidence);
        if (quiet && clean && !review.Truncated)
            state.Cleared.Add(Key(review.Repository, review.Pull, review.Sha));
        try
        {
            // Quiet: only a blocking finding speaks. A clean, failed or stopped review is silent (a failed one is a warning in the log).
            if (quiet && !(result.Status == ResultStatus.Completed && !clean))
            {
                if (result.Status != ResultStatus.Completed)
                    warn($"intake: {review.Repository}#{review.Pull}: quiet review ended {result.Status.ToString().ToLowerInvariant()}, nothing posted: {Plain(result.Summary, MaxSummary)}");
            }
            else if (!await HasCommentAsync(review.Repository, review.Pull, review.Sha, ct))
                await host.CommentAsync(review.Repository, review.Pull, Comment(review.Sha, result, settings.ReviewBlockConfidence, review.Truncated), ct);
        }
        catch (IntakeException e) when (e.Status is 404 or 410)
        {
            // The pull request is gone: nobody to tell.
            Done(review);
            return;
        }
        Done(review);
        if (result.Status != ResultStatus.Completed)
            return;
        if (!ReviewVerdict.IsClean(result.Claims, settings.ReviewBlockConfidence))
            await onBlocking(Round(review, result), ct);
        else if (review.Truncated)
            await host.SetLabelsAsync(review.Repository, review.Pull, [SweepLabels.NeedsYou], [], ct);
    }

    private void Done(PullReview review)
    {
        state.Reviews.Remove(review);
        state.Save(time.GetUtcNow());
    }

    /// <summary>The blocking findings as the answer of a review round. The id is a number made from the head, so a head is answered once; the author is chargehand itself.</summary>
    private PendingReview Round(PullReview review, ResultContract result)
    {
        var findings = result.Claims.Where(c => ReviewVerdict.IsBlocking(c, settings.ReviewBlockConfidence)).OrderByDescending(c => c.Confidence).Take(MaxFindings)
            .Select(c => $"{Plain(c.Text, MaxFinding)} (evidence: {Locators(c, result)})");
        _ = ulong.TryParse(review.Sha[..Math.Min(review.Sha.Length, 15)], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id);
        return new PendingReview($"c{id.ToString(CultureInfo.InvariantCulture)}", review.Repository, review.Pull, ReviewAuthor, string.Join("\n", findings.Select(f => $"- {f}")), null, null, time.GetUtcNow());
    }

    /// <summary>The comment for a finished review. Model text is neutralised: an @ gets a zero-width space so it pings no one, &lt; becomes an entity so it opens no HTML, and line breaks become spaces.</summary>
    public static string Comment(string sha, ResultContract result, decimal blockAt = 0.8m, bool truncated = false)
    {
        var text = new StringBuilder(MarkerFor(sha)).Append('\n');
        // A review that read only the start of the diff clears nothing: the rest was never read.
        if (!truncated && result.Status == ResultStatus.Completed && ReviewVerdict.IsClean(result.Claims, blockAt))
            text.Append(CleanMarkerFor(sha)).Append('\n');
        text.Append(GitHubIntake.Marker).Append("\n### chargehand review\n\n");
        if (result.Status == ResultStatus.Failed)
            text.Append(CultureInfo.InvariantCulture, $"The review failed (`{result.Error?.Code.ToString() ?? "unknown"}`): {Plain(result.Error?.Message ?? result.Summary, MaxSummary)}");
        else if (result.Status != ResultStatus.Completed)
            text.Append(CultureInfo.InvariantCulture, $"The review stopped with status `{result.Status.ToString().ToLowerInvariant()}`: {Plain(result.Summary, MaxSummary)}");
        else
            Findings(text, result);
        if (truncated)
            text.Append(CultureInfo.InvariantCulture, $"\n\nThe diff is longer than {MaxDiff.ToString(CultureInfo.InvariantCulture)} characters and the review read only its start, so chargehand does not merge this pull request; a person needs to.");
        text.Append(CultureInfo.InvariantCulture, $"\n\nRun `{result.TaskId}` at `{sha[..Math.Min(sha.Length, 12)]}`.");
        return text.ToString();
    }

    private static void Findings(StringBuilder text, ResultContract result)
    {
        text.Append(Plain(result.Summary, MaxSummary)).Append("\n\n");
        if (result.Claims.Count == 0)
        {
            text.Append("No findings.");
            return;
        }
        var shown = result.Claims.OrderByDescending(c => c.Confidence).Take(MaxFindings).ToList();
        if (result.Claims.Count > shown.Count)
            text.Append(CultureInfo.InvariantCulture, $"Showing {shown.Count} of {result.Claims.Count} findings, highest confidence first.\n\n");
        text.AppendJoin('\n', shown.Select(c => $"- {Plain(c.Text, MaxFinding)}\n  Confidence {c.Confidence.ToString("0.##", CultureInfo.InvariantCulture)}. Evidence: {Locators(c, result)}"));
    }

    private static string Locators(Claim claim, ResultContract result)
    {
        var found = claim.Evidence.Select(id => result.Evidence.FirstOrDefault(e => e.Id == id)?.Locator ?? id).Select(Code).ToList();
        return found.Count == 0 ? "none" : string.Join(", ", found);
    }

    private static string Code(string locator)
    {
        var one = locator.Replace('`', '\'').ReplaceLineEndings(" ");
        return $"`{(one.Length > MaxLocator ? one[..MaxLocator] + "..." : one)}`";
    }

    private static string Plain(string text, int max)
    {
        var one = text.Replace("@", "@​", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).ReplaceLineEndings(" ").Trim();
        return one.Length > max ? one[..max].TrimEnd() + "..." : one;
    }
}
