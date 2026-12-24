using System.Text.Json;
using Chargehand.Contracts;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Tests;

/// <summary>request/v1's origin (chargehand#1140): a caller names itself and the proposal a run carries out, and the run's summary shows it.</summary>
public sealed class RequestOriginTests
{
    private const string Body = """
        { "contract_version": "request/v1", "text": "Fix it.", "context": { "interactive": false, "preset": "default" },
          "origin": { "caller": "kiwi", "proposal_id": "p-42", "effects": ["open_pull_request"], "repos": ["Egoushka/kiwi"] } }
        """;

    [Fact]
    public void An_origin_survives_the_request_round_trip()
    {
        var request = JsonSerializer.Deserialize<RunRequest>(Body, ContractJson.Options)!;
        Assert.Equal("kiwi", request.Origin!.Caller);
        Assert.Equal("p-42", request.Origin.ProposalId);
        Assert.Equal(["open_pull_request"], request.Origin.Effects);
        Assert.Contains("\"proposal_id\":\"p-42\"", JsonSerializer.Serialize(request, ContractJson.Options));
    }

    [Fact]
    public void A_run_summary_shows_who_asked()
    {
        var request = JsonSerializer.Deserialize<RunRequest>(Body, ContractJson.Options)!;
        var start = new StartRecord("r1", DateTimeOffset.UnixEpoch, "t", request, Environment.ProcessId, Actor: "kiwi");
        var row = JsonlRunLog.SummaryOf(start, null);
        Assert.Equal("p-42", row.Origin!.ProposalId);
        Assert.Contains("\"origin\":{\"caller\":\"kiwi\"", JsonSerializer.Serialize(row, ContractJson.Options));
    }

    [Fact]
    public void A_request_with_no_origin_has_none_on_its_summary()
    {
        var request = JsonSerializer.Deserialize<RunRequest>(
            """{ "contract_version": "request/v1", "text": "Fix it.", "context": { "interactive": false, "preset": "default" } }""", ContractJson.Options)!;
        var row = JsonlRunLog.SummaryOf(new StartRecord("r2", DateTimeOffset.UnixEpoch, "t", request, Environment.ProcessId), null);
        Assert.Null(row.Origin);
    }
}
