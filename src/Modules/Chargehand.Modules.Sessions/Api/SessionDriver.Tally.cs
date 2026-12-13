using System.Text.Json;
using System.Text.RegularExpressions;
using Chargehand.Kernel;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Modules.Sessions.Api;

/// <summary>What <see cref="SessionDriver"/> reads from the stream: the running tally, the stop cause, and the report and questions at the end.</summary>
public static partial class SessionDriver
{
    /// <summary>The report is the last <c>```json</c> block of the last assistant text that has one; the questions are the lines after the last
    /// <c>NEEDS_INPUT:</c> line.</summary>
    private static (string? Report, List<string> Questions) Extract(Tally tally)
    {
        string? report = null;
        foreach (var text in tally.Texts)
            foreach (Match m in JsonBlock().Matches(text))
                try
                {
                    _ = JsonDocument.Parse(m.Groups[1].Value);
                    report = m.Groups[1].Value.Trim();
                }
                catch (JsonException) { }
        var questions = new List<string>();
        foreach (var text in tally.Texts)
        {
            var at = text.LastIndexOf("NEEDS_INPUT:", StringComparison.Ordinal);
            if (at < 0)
                continue;
            questions.Clear();
            foreach (var line in text[(at + "NEEDS_INPUT:".Length)..].Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                questions.Add(Numbering().Replace(line, "").Trim());
        }
        return (report, questions.Where(q => q.Length > 0).ToList());
    }

    /// <summary>What a finished session is told when its last message has no report block.</summary>
    private const string ReportRequest = "You finished, but your last message has no JSON report, so chargehand cannot read what you did. Do not change any file and do not run anything. "
        + "Reply with only the final report as one fenced ```json block with \"summary\" and \"claims\", exactly as the task's instructions describe.";

    /// <summary>What a finished session is told when it made no commit but left changes.</summary>
    private const string CommitRequest = "You finished, but your changes are not committed, and chargehand hands over only the commits on your branch: uncommitted files are lost. "
        + "Run `git status`. Commit the changes that are part of the task on the current branch as one Conventional Commit; leave scratch files and build output uncommitted. "
        + "Change nothing else and run nothing else, then reply with the final report as one fenced ```json block, as before.";

    /// <summary>A report block chargehand can start from: a JSON object with a summary (the host checks the rest).</summary>
    private static bool HasSummary(string report)
    {
        try
        {
            using var doc = JsonDocument.Parse(report);
            return doc.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(s.GetString());
        }
        catch (JsonException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"```json\s*(.*?)```", RegexOptions.Singleline)]
    private static partial Regex JsonBlock();

    [GeneratedRegex(@"^(\d+[.)]|[-*])\s*")]
    private static partial Regex Numbering();

    private sealed class StopCause
    {
        private readonly object _lock = new();

        public (SessionStatus Status, string Reason)? Cause { get; private set; }

        public DateTimeOffset At { get; private set; }

        /// <returns>True for the first cause only.</returns>
        public bool Set(SessionStatus status, string reason)
        {
            lock (_lock)
            {
                if (Cause is not null)
                    return false;
                Cause = (status, reason);
                At = DateTimeOffset.UtcNow;
                return true;
            }
        }
    }

    /// <summary>Running totals from the stream: per-message tokens while it runs (so a cap can bite), the <c>result</c> event's totals at the end. Each assistant message's usage
    /// carries its model and cache counts, so the cache totals and the dollar estimate are live too.</summary>
    private sealed class Tally(IReadOnlyDictionary<string, ModelPrice>? prices = null, string? model = null) : ISessionTally
    {
        private readonly Dictionary<string, (string? Model, TokenCounts Tokens)> _perMessage = [];
        // The messages since the last result: a result's totals replace them, and each resumed process (the check gate) ends in a result of its own.
        private readonly HashSet<string> _open = [];
        private long _resultIn, _resultOut, _resultCache, _resultCacheWrite;

        public List<string> Texts { get; } = [];
        public bool HasResult { get; private set; }
        public bool ResultIsError { get; private set; }
        public string? ResultText { get; private set; }

        /// <summary>The result's <c>api_error_status</c>: Claude Code 2.1.303 sets 429 when the subscription's session or weekly limit is hit.</summary>
        public int? ResultApiStatus { get; private set; }
        public decimal? CostUsd { get; private set; }
        public long Input => _resultIn + Open(t => t.Input);
        public long Output => _resultOut + Open(t => t.Output);
        public long CacheRead => _resultCache + Open(t => t.CacheRead);
        public long CacheWrite => _resultCacheWrite + Open(t => t.CacheWrite);
        public string? SessionId { get; private set; }
        public string? Model { get; private set; } = model;
        public Dictionary<string, TokenCounts> ModelUsage { get; } = [];

        /// <summary>The per-message tokens priced with the task's table, model by model; null without a table or when no message could be priced (unknown, never 0).</summary>
        public decimal? UsdEstimate => Estimate().Usd;

        /// <summary>Some message's model had no price, so <see cref="UsdEstimate"/> sums only the others.</summary>
        public bool UsdEstimatePartial => Estimate().Partial;

        private long Open(Func<TokenCounts, long> count) => _open.Sum(id => count(_perMessage[id].Tokens));

        /// <summary>A resumed process starts: the last one's result no longer says whether the session finished.</summary>
        public void NewProcess()
        {
            HasResult = false;
            ResultIsError = false;
            ResultApiStatus = null;
            LastText = null;
        }

        private (decimal? Usd, bool Partial) Estimate()
        {
            if (prices is null)
                return (null, false);
            var table = new PriceTable(prices);
            decimal total = 0;
            var any = false;
            var partial = false;
            foreach (var group in _perMessage.Values.GroupBy(v => v.Model ?? Model))
            {
                if (group.Key is { } model && DrivenTelemetry.Find(prices, model) is { } key)
                {
                    // each message on its own: a long-prompt tier is chosen by one request's prompt, not by the session's total
                    foreach (var message in group)
                        if (table.PriceRequestUsd(key, new TokenCounts(message.Tokens.Input, message.Tokens.Output, 0, message.Tokens.CacheRead, message.Tokens.CacheWrite)) is { } usd)
                        {
                            total += usd;
                            any = true;
                        }
                        else
                            partial = true;
                }
                else
                    partial = true;
            }
            return any ? (total, partial) : (null, false);
        }

        public string? LastText { get; private set; }

        public void SetSessionId(string id) => SessionId = id;

        public void SetModel(string model) => Model = model;

        public void AddMessageUsage(string id, string? model, TokenCounts tokens)
        {
            _perMessage[id] = (model, tokens);
            _open.Add(id);
        }

        public void AddText(string text)
        {
            Texts.Add(text);
            LastText = text;
        }

        public void SetResult(AgentResult result)
        {
            HasResult = true;
            ResultIsError = result.IsError;
            ResultApiStatus = result.ApiStatus;
            if (result.CostUsd is { } cost)
                CostUsd = (CostUsd ?? 0) + cost;
            if (result.Totals is { } totals)
            {
                _resultIn += totals.Input;
                _resultOut += totals.Output;
                _resultCache += totals.CacheRead;
                _resultCacheWrite += totals.CacheWrite;
                _open.Clear();
            }
            if (result.ModelUsage is { } perModel)
                foreach (var (name, counts) in perModel)
                    ModelUsage[name] = ModelUsage.TryGetValue(name, out var before)
                        ? new TokenCounts(before.Input + counts.Input, before.Output + counts.Output, 0, before.CacheRead + counts.CacheRead, before.CacheWrite + counts.CacheWrite)
                        : counts;
            if (result.Text is { } text)
            {
                ResultText = text;
                Texts.Add(text);
            }
        }
    }
}
