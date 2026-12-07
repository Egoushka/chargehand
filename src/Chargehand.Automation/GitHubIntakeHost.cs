using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Chargehand.Driven;
using Chargehand.Modules.Forge.Api;

namespace Chargehand.Automation;

/// <summary>The GitHub implementation of <see cref="IIntakeHost"/>: REST only. The token comes from <see cref="IInstallationTokens"/> and is redacted from every message. A list is read up to
/// <see cref="MaxPages"/> pages of 100.</summary>
public sealed class GitHubIntakeHost(HttpClient http, IInstallationTokens tokens) : IIntakeHost, ISecurityAlerts
{
    public const int MaxPages = 10;

    public async Task<IReadOnlyList<IntakeIssue>> LabeledAsync(string repository, string label, CancellationToken ct) =>
        [.. (await PagesAsync(repository, $"{RepoPath(repository)}/issues?state=open&labels={Uri.EscapeDataString(label)}", "the labelled issues", ct)).Select(Issue)];

    public async Task<LabelEvent?> LastLabelEventAsync(string repository, int number, string label, CancellationToken ct)
    {
        LabelEvent? last = null;
        foreach (var e in await PagesAsync(repository, $"{RepoPath(repository)}/issues/{number.ToString(CultureInfo.InvariantCulture)}/events", "the issue's events", ct))
            if (Text(e, "event") == "labeled" && e.TryGetProperty("label", out var l) && string.Equals(Text(l, "name"), label, StringComparison.OrdinalIgnoreCase))
                last = new LabelEvent(Long(e, "id"), Login(e, "actor"));
        return last;
    }

    public async Task<IntakeIssue> GetAsync(string repository, int number, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await SendAsync(repository, HttpMethod.Get, $"{RepoPath(repository)}/issues/{number.ToString(CultureInfo.InvariantCulture)}", null, "the issue", ct));
        return Issue(doc.RootElement);
    }

    public async Task<IReadOnlyList<IntakeComment>> CommentsSinceAsync(string repository, DateTimeOffset since, CancellationToken ct) =>
        [.. (await PagesAsync(repository, $"{RepoPath(repository)}/issues/comments?sort=created&direction=asc&since={Uri.EscapeDataString(since.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))}",
            "the comments", ct)).Select(c => Parse(() => new IntakeComment(Long(c, "id"), IssueNumber(c), Login(c, "user"), Text(c, "body") ?? "", Time(c, "updated_at"))))];

    public async Task<IntakePull> GetPullAsync(string repository, int number, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await SendAsync(repository, HttpMethod.Get, $"{RepoPath(repository)}/pulls/{number.ToString(CultureInfo.InvariantCulture)}", null, "the pull request", ct));
        return Parse(() => new IntakePull(number, doc.RootElement.GetProperty("head").GetProperty("ref").GetString() ?? "", FullName(doc.RootElement.GetProperty("head")),
            FullName(doc.RootElement.GetProperty("base")) ?? repository, Text(doc.RootElement, "state") == "open"));
    }

    public async Task<IReadOnlyList<ReviewComment>> ReviewCommentsSinceAsync(string repository, DateTimeOffset since, CancellationToken ct) =>
        [.. (await PagesAsync(repository, $"{RepoPath(repository)}/pulls/comments?sort=created&direction=asc&since={Uri.EscapeDataString(since.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))}",
            "the review comments", ct)).Select(c => Parse(() => new ReviewComment(Long(c, "id"), IssueNumber(c, "pull_request_url"), Login(c, "user"), Text(c, "body") ?? "", Text(c, "path") ?? "",
            OptionalInt(c, "line") ?? OptionalInt(c, "original_line"), c.TryGetProperty("in_reply_to_id", out var reply) && reply.ValueKind == JsonValueKind.Number, Time(c, "updated_at"))))];

    public async Task<IReadOnlyList<string>> CommentBodiesAsync(string repository, int number, CancellationToken ct) =>
        [.. (await PagesAsync(repository, $"{RepoPath(repository)}/issues/{number.ToString(CultureInfo.InvariantCulture)}/comments", "the conversation", ct)).Select(c => Text(c, "body") ?? "")];

    public async Task<IReadOnlyList<IntakeComment>> CommentsAsync(string repository, int number, CancellationToken ct) =>
        [.. (await PagesAsync(repository, $"{RepoPath(repository)}/issues/{number.ToString(CultureInfo.InvariantCulture)}/comments", "the conversation", ct))
            .Select(c => Parse(() => new IntakeComment(Long(c, "id"), number, Login(c, "user"), Text(c, "body") ?? "", Time(c, "updated_at"))))];

    public async Task<IReadOnlyList<string>> CommentBodiesByAsync(string repository, int number, string login, CancellationToken ct) =>
        [.. (await PagesAsync(repository, $"{RepoPath(repository)}/issues/{number.ToString(CultureInfo.InvariantCulture)}/comments", "the conversation", ct))
            .Where(c => string.Equals(Login(c, "user"), login, StringComparison.OrdinalIgnoreCase)).Select(c => Text(c, "body") ?? "")];

    public async Task<IReadOnlyList<ReviewablePull>> OpenPullsAsync(string repository, CancellationToken ct) =>
        [.. (await PagesAsync(repository, $"{RepoPath(repository)}/pulls?state=open", "the open pull requests", ct)).Select(p => Parse(() => new ReviewablePull(p.GetProperty("number").GetInt32(), Text(p, "title") ?? "",
            Text(p, "body") ?? "", Login(p, "user"), Text(p.GetProperty("head"), "sha") ?? "", p.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True, Text(p.GetProperty("head"), "ref") ?? "",
            string.Equals(FullName(p.GetProperty("head")), FullName(p.GetProperty("base")), StringComparison.OrdinalIgnoreCase))))];

    public async Task<IReadOnlyList<string>> ReviewersAsync(string repository, int number, CancellationToken ct) =>
        [.. (await PagesAsync(repository, $"{RepoPath(repository)}/pulls/{number.ToString(CultureInfo.InvariantCulture)}/reviews", "the pull request's reviews", ct)).Select(r => Parse(() => Login(r, "user")))];

    public async Task<IReadOnlyList<string>> PullFilesAsync(string repository, int number, CancellationToken ct) =>
        [.. (await PagesAsync(repository, $"{RepoPath(repository)}/pulls/{number.ToString(CultureInfo.InvariantCulture)}/files", "the pull request's files", ct)).Select(f => Parse(() => Text(f, "filename") ?? ""))];

    public Task<string> PullDiffAsync(string repository, int number, CancellationToken ct) =>
        SendAsync(repository, HttpMethod.Get, $"{RepoPath(repository)}/pulls/{number.ToString(CultureInfo.InvariantCulture)}", null, "the pull request's diff", DiffMedia, ct);

    public async Task<long> CommentAsync(string repository, int number, string body, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await SendAsync(repository, HttpMethod.Post, $"{RepoPath(repository)}/issues/{number.ToString(CultureInfo.InvariantCulture)}/comments", new { body }, "the comment", ct));
        return Parse(() => Long(doc.RootElement, "id"));
    }

    public async Task<IReadOnlyList<InstalledRepository>> InstalledRepositoriesAsync(CancellationToken ct)
    {
        IReadOnlyList<string> accounts;
        try
        {
            accounts = await tokens.AccountsAsync(ct);
        }
        catch (GitHubAppException e)
        {
            throw new IntakeException(e.Message);
        }
        List<InstalledRepository> all = [];
        foreach (var account in accounts)
            for (var page = 1; page <= MaxPages; page++)
            {
                // The token is the installation's: the repository part only names the account it is for.
                using var doc = JsonDocument.Parse(await SendAsync($"{account}/-", HttpMethod.Get, $"installation/repositories?per_page=100&page={page.ToString(CultureInfo.InvariantCulture)}", null, "the installation's repositories", ct));
                var items = Parse(() => doc.RootElement.GetProperty("repositories").EnumerateArray().Select(r => new InstalledRepository(Text(r, "full_name") ?? throw new KeyNotFoundException(),
                    Text(r, "clone_url") ?? throw new KeyNotFoundException(), r.TryGetProperty("archived", out var a) && a.ValueKind == JsonValueKind.True)).ToList());
                all.AddRange(items);
                if (items.Count < 100)
                    break;
            }
        return all;
    }

    public async Task<bool> EnsureLabelAsync(string repository, string label, CancellationToken ct)
    {
        try
        {
            await SendAsync(repository, HttpMethod.Get, $"{RepoPath(repository)}/labels/{Uri.EscapeDataString(label)}", null, "the label", ct);
            return false;
        }
        catch (IntakeException e) when (e.Status == 404)
        {
        }
        try
        {
            await SendAsync(repository, HttpMethod.Post, $"{RepoPath(repository)}/labels", new { name = label, color = "5319e7", description = "chargehand works on this issue" }, "the new label", ct);
            return true;
        }
        catch (IntakeException e) when (e.Status == 422)
        {
            // Someone created it in between.
            return false;
        }
    }

    public async Task<IReadOnlyList<IntakeIssue>> OpenIssuesAsync(string repository, CancellationToken ct) =>
        [.. (await PagesAsync(repository, $"{RepoPath(repository)}/issues?state=open", "the open issues", ct)).Select(Issue).Where(i => !i.IsPullRequest)];

    public async Task<IssueState?> IssueStateAsync(string repository, int number, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await SendAsync(repository, HttpMethod.Get, $"{RepoPath(repository)}/issues/{number.ToString(CultureInfo.InvariantCulture)}", null, "the issue's state", ct));
            return Parse(() => Text(doc.RootElement, "state") == "open" ? IssueState.Open : IssueState.Closed);
        }
        catch (IntakeException e) when (e.Status is 403 or 404)
        {
            return null;
        }
    }

    public async Task<LabelSync> SyncLabelAsync(string repository, SweepLabel label, CancellationToken ct)
    {
        var path = $"{RepoPath(repository)}/labels/{Uri.EscapeDataString(label.Name)}";
        string current;
        try
        {
            current = await SendAsync(repository, HttpMethod.Get, path, null, "the label", ct);
        }
        catch (IntakeException e) when (e.Status == 404)
        {
            await SendAsync(repository, HttpMethod.Post, $"{RepoPath(repository)}/labels", new { name = label.Name, color = label.Color, description = label.Description }, "the new label", ct);
            return LabelSync.Created;
        }
        using var doc = JsonDocument.Parse(current);
        if (string.Equals(Text(doc.RootElement, "color"), label.Color, StringComparison.OrdinalIgnoreCase) && (Text(doc.RootElement, "description") ?? "") == label.Description)
            return LabelSync.Unchanged;
        await SendAsync(repository, HttpMethod.Patch, path, new { color = label.Color, description = label.Description }, "the label's update", ct);
        return LabelSync.Updated;
    }

    public async Task SetLabelsAsync(string repository, int number, IReadOnlyList<string> add, IReadOnlyList<string> remove, CancellationToken ct)
    {
        var issue = $"{RepoPath(repository)}/issues/{number.ToString(CultureInfo.InvariantCulture)}/labels";
        if (add.Count > 0)
            await SendAsync(repository, HttpMethod.Post, issue, new { labels = add }, "the added labels", ct);
        foreach (var label in remove)
            try
            {
                await SendAsync(repository, HttpMethod.Delete, $"{issue}/{Uri.EscapeDataString(label)}", null, "the removed label", ct);
            }
            catch (IntakeException e) when (e.Status == 404)
            {
            }
    }

    public async Task<int> CreateIssueAsync(string repository, string title, string body, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await SendAsync(repository, HttpMethod.Post, $"{RepoPath(repository)}/issues", new { title, body }, "the new issue", ct));
        return Parse(() => doc.RootElement.GetProperty("number").GetInt32());
    }

    public Task EditBodyAsync(string repository, int number, string body, CancellationToken ct) =>
        SendAsync(repository, HttpMethod.Patch, $"{RepoPath(repository)}/issues/{number.ToString(CultureInfo.InvariantCulture)}", new { body }, "the issue's body", ct);

    /// <summary>One page of 100 of each kind (<c>code-scanning/alerts</c>, <c>dependabot/alerts</c>, <c>state=open</c>). A kind GitHub refuses (403: not enabled or no permission; 404: no analysis) is skipped
    /// with its reason; the App needs Code scanning alerts and Dependabot alerts read.</summary>
    public async Task<SecurityAlertsRead> OpenAlertsAsync(string repository, CancellationToken ct)
    {
        List<SecurityAlert> alerts = [];
        List<string> skipped = [];
        foreach (var (kind, path, read) in new (string, string, Func<JsonElement, SecurityAlert>)[]
            { (SecurityAlerts.CodeScanning, "code-scanning/alerts", CodeScanningAlert), (SecurityAlerts.Dependabot, "dependabot/alerts", DependabotAlert) })
        {
            try
            {
                using var doc = JsonDocument.Parse(await SendAsync(repository, HttpMethod.Get, $"{RepoPath(repository)}/{path}?state=open&per_page=100", null, $"the {kind} alerts", ct));
                alerts.AddRange(doc.RootElement.EnumerateArray().Select(a => Parse(() => read(a))));
            }
            catch (IntakeException e) when (e.Status is 403 or 404)
            {
                skipped.Add($"{kind}: {e.Message}");
            }
            catch (JsonException)
            {
                throw new IntakeException($"GitHub answered the {kind} alerts with a body that is not a list");
            }
        }
        return new SecurityAlertsRead(alerts, skipped);
    }

    private static SecurityAlert CodeScanningAlert(JsonElement a)
    {
        var rule = a.GetProperty("rule");
        var instance = a.TryGetProperty("most_recent_instance", out var i) && i.ValueKind == JsonValueKind.Object ? i : default;
        var location = instance.ValueKind == JsonValueKind.Object && instance.TryGetProperty("location", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;
        var where = location.ValueKind == JsonValueKind.Object ? $"{Text(location, "path")}:{OptionalInt(location, "start_line")?.ToString(CultureInfo.InvariantCulture) ?? "?"}" : "no location";
        var message = instance.ValueKind == JsonValueKind.Object && instance.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.Object ? Text(m, "text") : null;
        var tool = a.TryGetProperty("tool", out var t) && t.ValueKind == JsonValueKind.Object ? Text(t, "name") : null;
        return new SecurityAlert(SecurityAlerts.CodeScanning, a.GetProperty("number").GetInt32(), Text(rule, "security_severity_level") ?? Text(rule, "severity") ?? "unknown",
            OneLine(Text(rule, "description") ?? Text(rule, "id") ?? "a code-scanning rule"),
            $"Rule {Text(rule, "id") ?? "?"}{(tool is null ? "" : $" ({tool})")} at {where}{(message is null ? "" : $": {message}")}", Text(a, "html_url"));
    }

    private static SecurityAlert DependabotAlert(JsonElement a)
    {
        var advisory = a.GetProperty("security_advisory");
        var vulnerability = a.GetProperty("security_vulnerability");
        var package = vulnerability.GetProperty("package");
        var patched = vulnerability.TryGetProperty("first_patched_version", out var p) && p.ValueKind == JsonValueKind.Object ? Text(p, "identifier") : null;
        var manifest = a.TryGetProperty("dependency", out var d) && d.ValueKind == JsonValueKind.Object ? Text(d, "manifest_path") : null;
        var ids = string.Join(", ", new[] { Text(advisory, "ghsa_id"), Text(advisory, "cve_id") }.OfType<string>());
        return new SecurityAlert(SecurityAlerts.Dependabot, a.GetProperty("number").GetInt32(), Text(vulnerability, "severity") ?? Text(advisory, "severity") ?? "unknown",
            OneLine(Text(advisory, "summary") ?? "a vulnerable dependency"),
            $"Package {Text(package, "ecosystem")} {Text(package, "name")}{(manifest is null ? "" : $" in {manifest}")}, vulnerable {Text(vulnerability, "vulnerable_version_range") ?? "?"}, "
            + $"first patched {patched ?? "none yet"}{(ids.Length == 0 ? "" : $" ({ids})")}", Text(a, "html_url"));
    }

    private static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();

    private async Task<IReadOnlyList<JsonElement>> PagesAsync(string repository, string path, string what, CancellationToken ct)
    {
        List<JsonElement> all = [];
        for (var page = 1; page <= MaxPages; page++)
        {
            using var doc = JsonDocument.Parse(await SendAsync(repository, HttpMethod.Get, $"{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}per_page=100&page={page.ToString(CultureInfo.InvariantCulture)}", null, what, ct));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                throw new IntakeException($"GitHub answered {what} with a body that is not a list");
            var items = doc.RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
            all.AddRange(items);
            if (items.Count < 100)
                break;
        }
        return all;
    }

    private static IntakeIssue Issue(JsonElement e) => Parse(() => new IntakeIssue(e.GetProperty("number").GetInt32(), Text(e, "title") ?? "", Text(e, "body") ?? "", Login(e, "user"),
        e.TryGetProperty("pull_request", out var pr) && pr.ValueKind == JsonValueKind.Object, [.. e.GetProperty("labels").EnumerateArray().Select(l => Text(l, "name") ?? "")], Time(e, "updated_at")));

    private static string? FullName(JsonElement side) => side.TryGetProperty("repo", out var repo) && repo.ValueKind == JsonValueKind.Object ? Text(repo, "full_name") : null;

    private static int? OptionalInt(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    /// <summary>The number at the end of a comment's <c>issue_url</c> (<c>.../issues/12</c>) or <c>pull_request_url</c> (<c>.../pulls/12</c>).</summary>
    private static int IssueNumber(JsonElement comment, string member = "issue_url")
    {
        var url = Text(comment, member) ?? "";
        return int.TryParse(url[(url.LastIndexOf('/') + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new IntakeException("GitHub answered a comment with no issue");
    }

    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long Long(JsonElement e, string name) => e.GetProperty(name).GetInt64();

    private static DateTimeOffset Time(JsonElement e, string name) => e.GetProperty(name).GetDateTimeOffset();

    /// <summary>A deleted account has a null user; its login is empty and so never allowed.</summary>
    private static string Login(JsonElement e, string name) => e.TryGetProperty(name, out var u) && u.ValueKind == JsonValueKind.Object ? Text(u, "login") ?? "" : "";

    private static T Parse<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException or JsonException)
        {
            throw new IntakeException("GitHub answered with a body that is not what intake reads");
        }
    }

    private static (string Owner, string Name) Split(string repository)
    {
        var slash = repository.IndexOf('/', StringComparison.Ordinal);
        return (repository[..slash], repository[(slash + 1)..]);
    }

    private static string RepoPath(string repository)
    {
        var (owner, name) = Split(repository);
        return $"repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(name)}";
    }

    private const string JsonMedia = "application/vnd.github+json";
    private const string DiffMedia = "application/vnd.github.diff";

    private Task<string> SendAsync(string repository, HttpMethod method, string path, object? body, string what, CancellationToken ct) =>
        SendAsync(repository, method, path, body, what, JsonMedia, ct);

    private async Task<string> SendAsync(string repository, HttpMethod method, string path, object? body, string what, string accept, CancellationToken ct)
    {
        string token;
        try
        {
            var (owner, name) = Split(repository);
            token = await tokens.GetAsync(owner, name, ct);
        }
        catch (GitHubAppException e)
        {
            throw new IntakeException(e.Message);
        }
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("chargehand", "1"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        try
        {
            using var response = await http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                throw new IntakeException(Redact($"GitHub answered {(int)response.StatusCode} to {what}: {Message(text)}", token), (int)response.StatusCode);
            return text;
        }
        catch (HttpRequestException e)
        {
            throw new IntakeException(Redact($"{what} could not be reached: {e.Message}", token));
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IntakeException($"{what} could not be reached: GitHub did not answer within {http.Timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s");
        }
    }

    private static string Message(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var message = Text(doc.RootElement, "message") ?? "no message";
            return message.Length > 300 ? message[..300] : message;
        }
        catch (JsonException)
        {
            return body.Length > 200 ? body[..200] : body;
        }
    }

    private static string Redact(string text, string token) => token.Length >= 4 ? text.Replace(token, "[redacted]", StringComparison.Ordinal) : text;
}
