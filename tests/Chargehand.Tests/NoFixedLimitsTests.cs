using System.Reflection;
using Chargehand.Config;

namespace Chargehand.Tests;

/// <summary>Spec check A4: concurrency and admission are derived from the live load, so the profile's keys for them are optional overrides and never carry a number of their own.</summary>
public sealed class NoFixedLimitsTests
{
    private static readonly string[] Keys = ["MaxConcurrentRuns", "MaxParallelTotal", "MaxParallel", "MaxSessionCalls"];

    [Theory]
    [InlineData(typeof(HttpSettings))]
    [InlineData(typeof(DrivenSettings))]
    public void A_concurrency_key_of_the_profile_defaults_to_null_not_to_a_number(Type settings)
    {
        var found = settings.GetConstructors().Single().GetParameters().Where(p => Keys.Contains(p.Name)).ToList();
        Assert.NotEmpty(found);
        foreach (var p in found)
        {
            Assert.True(Nullable.GetUnderlyingType(p.ParameterType) is not null, $"{settings.Name}.{p.Name} must be nullable: null means derived from the load");
            Assert.Null(p.DefaultValue);
        }
    }

    [Fact]
    public void No_default_profile_has_a_concurrency_number()
    {
        var driven = new DrivenSettings();
        Assert.Null(driven.MaxParallel);
        Assert.Null(driven.MaxParallelTotal);
        Assert.Null(driven.MaxSessionCalls);
    }
}
