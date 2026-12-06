using Chargehand.Modules.Tasks.Api;

namespace Chargehand.Modules.Tasks.Tests;

/// <summary>With no <c>max_parallel_total</c> the gate bounds nothing until the gateway refuses; then it halves what is running.</summary>
public sealed class GatewayGateTests
{
    [Fact]
    public void With_no_ceiling_every_start_enters_until_a_refusal_halves_what_runs()
    {
        var gate = new GatewayGate(null);
        for (var i = 0; i < 12; i++)
            Assert.True(gate.TryEnter());
        gate.RateLimited(null);
        Assert.Equal(6, gate.Effective);
        Assert.False(gate.TryEnter());
    }

    [Fact]
    public void A_ceiling_still_bounds_the_pool_and_halves_from_it()
    {
        var gate = new GatewayGate(4);
        for (var i = 0; i < 4; i++)
            Assert.True(gate.TryEnter());
        Assert.False(gate.TryEnter());
        gate.RateLimited(null);
        Assert.Equal(2, gate.Effective);
    }
}
