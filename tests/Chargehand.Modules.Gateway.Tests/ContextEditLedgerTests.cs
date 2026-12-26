using System.Text.Json;
using Chargehand.Modules.Gateway.Api;

namespace Chargehand.Modules.Gateway.Tests;

/// <summary>CE-2: the gateway's log lines carry <c>applied_edits</c> and cleared-token counts, and the ledger sums them per run.</summary>
public class ContextEditLedgerTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);

    private static string Line(string? run, int status, long tokens, int appliedEdits = 0, long clearedTokens = 0, int clearedTools = 0)
    {
        var e = new GatewayEvent(At, run, status, tokens, "", AppliedEdits: appliedEdits, ClearedTokens: clearedTokens, ClearedToolUses: clearedTools);
        return JsonSerializer.Serialize(new GatewayLogLine(e.At, e.RunId, e.Status, e.Tokens, e.Reason, e.Fallback, e.Usd, e.TotalUsd, e.Calls, e.Closed, e.LimitedUntil, e.Context,
            e.AppliedEdits, e.ClearedTokens, e.ClearedToolUses), GatewayJsonContext.Default.GatewayLogLine);
    }

    [Fact]
    public void A_line_with_no_edit_keeps_the_old_shape_and_is_not_counted()
    {
        var plain = Line("run-a", 200, 120);

        Assert.DoesNotContain("applied_edits", plain);
        Assert.DoesNotContain("cleared_tokens", plain);
        Assert.Equal(ContextEditLedger.None, ContextEditLedger.Parse(plain));
    }

    [Fact]
    public void Edit_lines_are_summed_per_run_and_in_total()
    {
        var log = string.Join('\n',
            "model endpoint listening on 0.0.0.0:3129, forwarding to api.example.test",
            Line("run-a", 200, 120, appliedEdits: 1, clearedTokens: 40_000, clearedTools: 2),
            Line("run-b", 200, 150, appliedEdits: 1, clearedTokens: 12_000, clearedTools: 1),
            Line("run-a", 200, 100, appliedEdits: 2, clearedTokens: 5_000, clearedTools: 3),
            Line("run-a", 200, 90));

        var ledger = ContextEditLedger.Parse(log);

        Assert.Equal(4, ledger.AppliedEdits);
        Assert.Equal(57_000, ledger.ClearedTokens);
        Assert.Equal(6, ledger.ClearedToolUses);
        Assert.Equal(3, ledger.Calls);
        Assert.Equal(new RunContextEdits(3, 45_000, 5, 2), ledger.ByRun["run-a"]);
        Assert.Equal(new RunContextEdits(1, 12_000, 1, 1), ledger.ByRun["run-b"]);
        Assert.False(ledger.ByRun.ContainsKey("run-c"));
    }

    [Fact]
    public void Ledgers_add_across_runners()
    {
        var a = ContextEditLedger.Parse(Line("run-a", 200, 120, appliedEdits: 1, clearedTokens: 40_000, clearedTools: 2));
        var b = ContextEditLedger.Parse(Line("run-a", 200, 100, appliedEdits: 1, clearedTokens: 10_000, clearedTools: 1) + "\n"
            + Line("run-b", 200, 100, appliedEdits: 1, clearedTokens: 1_000, clearedTools: 1));

        var sum = a.Plus(b);

        Assert.Equal(3, sum.AppliedEdits);
        Assert.Equal(51_000, sum.ClearedTokens);
        Assert.Equal(4, sum.ClearedToolUses);
        Assert.Equal(3, sum.Calls);
        Assert.Equal(new RunContextEdits(2, 50_000, 3, 2), sum.ByRun["run-a"]);
        Assert.Equal(new RunContextEdits(1, 1_000, 1, 1), sum.ByRun["run-b"]);
        Assert.Same(sum, sum.Plus(ContextEditLedger.None));
        Assert.Same(sum, ContextEditLedger.None.Plus(sum));
    }

    [Fact]
    public void Lines_that_are_not_the_model_endpoint_are_ignored()
    {
        var log = string.Join('\n',
            """{"at":"2026-12-26T10:00:00+00:00","run":"r","host":"example.test","port":443,"allowed":true,"reason":"ok","applied_edits":"not a number"}""",
            "not json",
            "{broken applied_edits",
            Line("run-a", 200, 120, appliedEdits: 1, clearedTokens: 9_000, clearedTools: 1));

        var ledger = ContextEditLedger.Parse(log);

        Assert.Equal(1, ledger.AppliedEdits);
        Assert.Equal(9_000, ledger.ClearedTokens);
        Assert.Equal(1, ledger.Calls);
        Assert.Single(ledger.ByRun);
    }
}
