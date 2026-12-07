using System.Reflection;
using Chargehand.Config;
using Chargehand.Server;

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

    [Fact]
    public void No_constant_of_the_server_bounds_the_unfinished_runs()
    {
        var found = typeof(RunService).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(f => f.IsLiteral && f.FieldType == typeof(int) && f.Name.Contains("Unfinished", StringComparison.OrdinalIgnoreCase)).Select(f => f.Name).ToList();
        Assert.Empty(found);
    }

    [Fact]
    public void The_source_declares_no_integer_constant_for_the_unfinished_runs()
    {
        var root = Repo.Path("src");
        var hits = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), @"\bconst\s+(int|long)\s+\w*Unfinished\w*\s*="))
            .ToList();
        Assert.Empty(hits);
    }
}
