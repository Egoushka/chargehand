using System.Diagnostics;
using System.Text.Json;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Modules.Oversight.Api;

namespace Chargehand.Modules.Sessions.Api;

public static partial class SessionDriver
{
    /// <summary>The goal reminder of a session, the file the hook claims and the text it carries.</summary>
    private sealed record Reminding(GoalReminder Gate, string File, string Text);

    /// <summary>One running session: what <see cref="RunAsync"/> watches while Claude Code runs (the first process, then one per check-gate round, each resuming the session), and
    /// the outcome it writes when it ends.</summary>
    private sealed class Run(SessionOptions options, StreamWriter stream, StallDetector detector, Governor? governor, StreamWriter? governorLog, SemaphoreSlim governorGate,
        Reminding? reminder)
    {
        private Process _process = null!;
        private int? _exitCode;
        private bool _checksFailed;
        private readonly SessionTask _task = options.Task;
        private readonly Tally _tally = new(options.Task.Prices ?? PriceCatalog.Shipped, options.Task.Model);
        private readonly SessionTrace _trace = new();
        private readonly SessionActions _actions = new(options.Task.RunId, options.Secrets);
        private readonly StopCause _stoppedBy = new();
        private readonly List<GovernorDecision> _decisions = [];
        private SessionUsage? _lastUsage;
        private string? _stage;
        private int _waited;
        private decimal? _spentSoFar;
        private readonly Stopwatch _checks = new();

        private async Task Govern(IReadOnlyList<GovernorDecision> made)
        {
            if (governorLog is null || made.Count == 0)
                return;
            await governorGate.WaitAsync(CancellationToken.None);
            try
            {
                // In enforce mode the strongest decision (a stop over a checkpoint) ends the session if nothing else has; only that one is logged as acted on.
                if (_task.Governor is { Mode: GovernorMode.Enforce } && made.Where(d => d.Mode == GovernorMode.Enforce && Governor.StopReason(d) is not null).OrderByDescending(d => d.Action).FirstOrDefault() is { } acting
                    && _stoppedBy.Set(SessionStatus.Stalled, Governor.StopReason(acting)!))
                {
                    made = [.. made.Select(d => d == acting ? d with { Acted = true } : d)];
                    Interrupt(_process);
                }
                foreach (var d in made)
                {
                    if (_decisions.Count < MaxGovernorDecisions)
                        _decisions.Add(d);
                    await governorLog.WriteLineAsync(Redact(JsonSerializer.Serialize(d, LineJson.GovernorDecision), options.Secrets));
                }
                await governorLog.FlushAsync(CancellationToken.None);
            }
            finally
            {
                governorGate.Release();
            }
        }

        /// <summary>Starts one Claude Code process and watches it until it exits.</summary>
        public async Task DriveAsync(ProcessStartInfo psi, string? start, DateTimeOffset started, CancellationToken ct)
        {
            using var current = Process.Start(psi) ?? throw new InvalidOperationException("could not start Claude Code");
            _process = current;
            _process.StandardInput.Close();
            var stderr = _process.StandardError.ReadToEndAsync(ct);
            var reader = Task.Run(() => ReadAsync(ct), ct);
            var exit = _process.WaitForExitAsync(ct);
            var measuring = await WatchAsync(exit, start, started, ct);
            await exit;
            await reader;
            _ = await stderr;
            if (measuring is not null)
                await measuring;
            _exitCode = _process.ExitCode;
        }

        /// <summary>Runs <paramref name="begin"/>'s process; while it ends on the subscription's rate limit and <see cref="QuotaWait"/> allows, sleeps to the reset and resumes the session (ADR 0096).
        /// With no session id yet (the limit hit before the first message) it starts <paramref name="begin"/> again.</summary>
        public async Task DriveWaitingAsync(Func<ProcessStartInfo> begin, Func<(string SessionId, string Prompt), ProcessStartInfo> resume, string? start, DateTimeOffset started, CancellationToken ct)
        {
            await DriveAsync(begin(), start, started, ct);
            while (_stoppedBy.Cause is null && WaitFor() is { } delay)
            {
                _waited++;
                await stream.WriteLineAsync($$"""{"type":"system","subtype":"quota_wait","resume_at":"{{DateTimeOffset.UtcNow + delay:O}}"}""");
                await stream.FlushAsync(ct);
                await (options.Delay ?? Task.Delay)(delay, ct);
                detector.Touch(DateTimeOffset.UtcNow);
                var session = _tally.SessionId;
                _tally.NewProcess();
                await DriveAsync(session is null ? begin() : resume((session, QuotaWait.ResumePrompt)), start, DateTimeOffset.UtcNow, ct);
            }
        }

        private TimeSpan? WaitFor()
        {
            var now = DateTimeOffset.UtcNow;
            var allowed = _task.QuotaWaitMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : QuotaWait.Longest;
            return QuotaWait.Delay(_tally.HasResult && _tally.ResultIsError, _tally.ResultText, _tally.ResultApiStatus, now, _waited, TimeSpan.FromTicks(Math.Min(allowed.Ticks, detector.Remaining(now).Ticks)), options.Command.Agent);
        }

        /// <summary>The check gate: while the session finished on its own, run the repository's checks and the task's criteria, and look for a CI-configuration edit
        /// (issue #527: chargehand refuses to push one, so it is caught here, before the handover would refuse it after the whole session ran). A failure resumes the
        /// session with the failure as its next turn, at most <see cref="SessionTask.CheckRetries"/> times and within the wall clock.</summary>
        /// <returns>The last round's results; null when none ran.</returns>
        public async Task<IReadOnlyList<CheckResult>?> GateAsync(IReadOnlyList<string> rules, string? start, Func<(string SessionId, string Prompt), ProcessStartInfo> resume,
            CancellationToken ct)
        {
            var check = _task.Check is { Count: > 0 } declared ? SessionChecks.Shell(declared) : null;
            // The bare arm takes no gate (ADR 0080); a workspace with no commit yet has nothing to diff for a CI edit either.
            var ciAware = !_task.Bare && start is not null;
            if (rules.Count == 0 && _task.Acceptance is not { Count: > 0 } && check is null && !ciAware)
                return null;
            IReadOnlyList<CheckResult>? results = null;
            for (var attempt = 1; Finished(); attempt++)
            {
                _checks.Start();
                var ci = ciAware ? SessionChecks.CiResults(await ChangedPathsAsync(options.WorkDirectory, start!, ct), attempt) : [];
                // A round that goes back to the session stops at a failed declared check: it builds and tests the whole repository, so the rules after it only cost time (issue #781).
                var others = await SessionChecks.RunAllAsync(rules, _task.Acceptance, options.WorkDirectory, attempt, options.Secrets, ct, declared: check,
                    stopAfterFailedCheck: attempt <= _task.CheckRetries && _tally.SessionId is not null);
                _checks.Stop();
                results = [.. ci, .. others];
                if (results.Count == 0)
                    return null;
                if (results.All(r => r.Passed))
                    return results;
                if (attempt > _task.CheckRetries || _tally.SessionId is not { } session || detector.Check(DateTimeOffset.UtcNow) is StallReason.WallClock)
                {
                    _checksFailed = true;
                    return results;
                }
                // The checks' own time is not the session's silence.
                detector.Touch(DateTimeOffset.UtcNow);
                _tally.NewProcess();
                await DriveWaitingAsync(() => resume((session, SessionChecks.Feedback(results, attempt, _task.CheckRetries))), resume, start, DateTimeOffset.UtcNow, ct);
            }
            // A resumed session that did not finish keeps its own status.
            return results;
        }

        /// <summary>The one extra turn for a session that finished on its own without a usable report: it asks for the report and nothing else, so the branch is the one the checks passed.</summary>
        public async Task ReportAsync(string? start, Func<(string SessionId, string Prompt), ProcessStartInfo> resume, CancellationToken ct)
        {
            if (_checksFailed || !Finished() || Extract(_tally).Report is { } report && HasSummary(report) || _tally.SessionId is not { } session
                || detector.Check(DateTimeOffset.UtcNow) is StallReason.WallClock)
                return;
            detector.Touch(DateTimeOffset.UtcNow);
            _tally.NewProcess();
            await DriveWaitingAsync(() => resume((session, ReportRequest)), resume, start, DateTimeOffset.UtcNow, ct);
        }

        /// <summary>A finished session that made no commit of its own but left changes is asked once to commit them: the handover takes only the branch's commits, so its files
        /// would be lost. The session decides what belongs to the task; its scratch files stay out (issue #666).</summary>
        public async Task CommitAsync(string? start, string? from, Func<(string SessionId, string Prompt), ProcessStartInfo> resume, CancellationToken ct)
        {
            if (_task.Bare || _checksFailed || !Finished() || _tally.SessionId is not { } session || detector.Check(DateTimeOffset.UtcNow) is StallReason.WallClock
                || !await UncommittedAsync(options, from, ct))
                return;
            detector.Touch(DateTimeOffset.UtcNow);
            _tally.NewProcess();
            await DriveWaitingAsync(() => resume((session, CommitRequest)), resume, start, DateTimeOffset.UtcNow, ct);
        }

        private bool Finished() => _stoppedBy.Cause is null && _tally.HasResult && !_tally.ResultIsError && Extract(_tally).Questions.Count == 0;

        private void Remind()
        {
            if (reminder is null || !reminder.Gate.Due(DateTimeOffset.UtcNow, detector.Turns))
                return;
            try
            {
                File.WriteAllText(reminder.File + ".tmp", GoalReminder.Payload(reminder.Text));
                File.Move(reminder.File + ".tmp", reminder.File, overwrite: true);
            }
            catch (IOException)
            {
                // A reminder that cannot be written only waits for the next interval.
            }
        }

        /// <summary>Appends the session's new tool calls to its action log (ADR 0090); a log that cannot be written does not stop the session.</summary>
        private void Record(IReadOnlyList<Chargehand.Modules.Journal.Api.ActionEvent> calls)
        {
            try
            {
                foreach (var call in calls)
                    Chargehand.Modules.Journal.Api.ActionLog.Append(options.OutDirectory, call);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
            }
        }

        public async Task ReadAsync(CancellationToken ct)
        {
            string? line;
            while ((line = await _process.StandardOutput.ReadLineAsync(ct)) is not null)
            {
                await stream.WriteLineAsync(Redact(line, options.Secrets));
                await stream.FlushAsync(ct);
                JsonElement e;
                try { e = JsonDocument.Parse(line).RootElement; }
                catch (JsonException) { continue; }
                var now = DateTimeOffset.UtcNow;
                detector.OnEvent(e, now);
                options.Command.Agent.Fold(e, _tally);
                _trace.OnEvent(e);
                Record(_actions.OnEvent(e, now));
                _stage = Adherence.StageOf(e) ?? _stage;
                if (governor is not null)
                {
                    IReadOnlyList<GovernorDecision> made;
                    lock (governor)
                    {
                        _spentSoFar = _tally.UsdEstimate;
                        made = governor.OnEvent(e, detector.Turns, _spentSoFar, now);
                    }
                    await Govern(made);
                }
                WriteUsage(options.OutDirectory, new SessionUsage(_tally.Input + _tally.Output, detector.Turns, _stage, _tally.CacheRead, _tally.CacheWrite, _tally.UsdEstimate, _tally.UsdEstimatePartial), ref _lastUsage);
                if (_task.MaxTokens is { } cap && _tally.Input + _tally.Output >= cap && _stoppedBy.Set(SessionStatus.TokenCap, "token_cap"))
                    Interrupt(_process);
            }
        }

        /// <returns>The diff measure still running when the session exited, if any.</returns>
        public async Task<Task?> WatchAsync(Task exit, string? start, DateTimeOffset started, CancellationToken ct)
        {
            using var watch = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            Task? measuring = null;
            var measuredAt = (Turn: 0, At: started);
            while (!exit.IsCompleted)
            {
                var tick = watch.WaitForNextTickAsync(ct).AsTask();
                await Task.WhenAny(exit, tick);
                if (exit.IsCompleted)
                    break;
                if (governor is not null && start is not null && measuring is not { IsCompleted: false } && detector.Turns > measuredAt.Turn
                    && DateTimeOffset.UtcNow - measuredAt.At >= DiffEvery)
                {
                    measuredAt = (detector.Turns, DateTimeOffset.UtcNow);
                    var turn = measuredAt.Turn;
                    measuring = MeasureAsync(options.WorkDirectory, start, lines =>
                    {
                        lock (governor)
                            return governor.OnDiff(lines, turn, _spentSoFar, DateTimeOffset.UtcNow);
                    }, Govern, ct);
                }
                Remind();
                if (detector.Check(DateTimeOffset.UtcNow) is { } stall && _stoppedBy.Set(SessionStatus.Stalled, StallDetector.Wire(stall)))
                    Interrupt(_process);
                if (_stoppedBy.Cause is not null && !exit.IsCompleted && DateTimeOffset.UtcNow - _stoppedBy.At > Grace)
                    _process.Kill(entireProcessTree: true);
            }
            return measuring;
        }

        private double? ChecksSeconds(IReadOnlyList<CheckResult>? checks) => checks is null ? null : Math.Round(_checks.Elapsed.TotalSeconds, 1);

        public async Task<SessionOutcome> FinishAsync(string? start, IReadOnlyList<CheckResult>? checks, CancellationToken ct)
        {
            string? governorHash = null;
            if (governorLog is not null)
            {
                await governorLog.DisposeAsync();
                governorHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(options.OutDirectory, GovernorFile), ct)));
            }

            // The bare arm (ADR 0080) commits once, as the person who ran it would, and writes no handoff.
            var snapshotNote = _task.Bare ? await SnapshotAsync(options, "", detector.Turns, ct, BareSubject)
                : _stoppedBy.Cause is { } stopped ? await SnapshotAsync(options, stopped.Reason, detector.Turns, ct) : null;
            if (_stoppedBy.Cause is { } stoppedFor && !_task.Bare)
                await WriteHandoffAsync(options, start, stoppedFor.Reason, detector.Turns, _trace, ct);
            var bundle = await BundleAsync(options, ct);
            var commits = bundle && start is not null ? await CommitsAsync(options, start, ct) : 0;
            var (report, questions) = _task.Bare ? ((string?)null, new List<string>()) : Extract(_tally);
            if (report is not null)
                await File.WriteAllTextAsync(Path.Combine(options.OutDirectory, "driven-report.json"), Redact(report, options.Secrets), ct);
            var (status, reason) = Conclude(options.Command.Agent, _stoppedBy, _tally, questions, _checksFailed);
            await stream.DisposeAsync();
            var streamHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(options.OutDirectory, "stream.jsonl"), ct)));
            var outcome = new SessionOutcome(status, reason, detector.Turns, _tally.Input, _tally.Output, _tally.CacheRead, _tally.CostUsd, _exitCode,
                [.. questions.Select(q => Redact(q, options.Secrets))], bundle, streamHash, _tally.CacheWrite, _tally.SessionId, _tally.Model, _tally.ModelUsage.Count == 0 ? null : _tally.ModelUsage,
                _tally.UsdEstimate, status == SessionStatus.RateLimited ? options.Command.Agent.ResetsAt(_tally.ResultText, DateTimeOffset.UtcNow) : null, _tally.UsdEstimatePartial, commits, snapshotNote,
                governor is null ? null : _decisions, governorHash, checks, reminder?.Gate.Sent ?? 0, _task.Bare, ChecksSeconds(checks));
            await File.WriteAllTextAsync(Path.Combine(options.OutDirectory, "session-outcome.json"), Redact(JsonSerializer.Serialize(outcome, OutcomeJson.SessionOutcome), options.Secrets), ct);
            return outcome;
        }
    }
}
