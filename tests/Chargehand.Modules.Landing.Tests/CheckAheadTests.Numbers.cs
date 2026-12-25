using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Tests;

public sealed partial class CheckAheadTests
{
    [Fact]
    public async Task A_check_answered_ahead_is_recorded_as_such()
    {
        var service = await ServiceAsync();
        var landings = Submit(service, Change(service, "c1"), Change(service, "c2"));
        await _runner.StartedAsync("c1");
        await _runner.StartedAsync("c1 c2");
        _runner.End("c1 c2", passes: true);
        _runner.End("c1", passes: true);
        await Task.WhenAll(landings).WaitAsync(Soon);

        var rows = service.Ledger.Rows("stage").Where(r => r["what"][0] == "check").ToDictionary(r => r["id"][0]);

        Assert.Equal(("run", "0"), (rows["c1"]["source"][0], rows["c1"]["ahead"][0]));
        Assert.Equal(("ahead", "1"), (rows["c2"]["source"][0], rows["c2"]["ahead"][0]));
        Assert.Equal("c1", rows["c2"]["behind"][0]);
        Assert.True(rows["c2"].ContainsKey("ahead_wait_s"));
    }
}
