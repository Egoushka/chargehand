namespace Chargehand.Modules.Landing.Engine;

/// <summary>One selected check unit: its id, command, covered paths, and whether it is pure enough for the proof gate.</summary>
internal sealed record ProofUnit(string Id, string Run, IReadOnlyList<string> Paths, bool Git, bool Pure)
{
    /// <summary>The harness and <c>tests/units.toml</c> of this unit: what it covers besides its own script and targets.</summary>
    public IReadOnlySet<string> Common { get; init; } = new HashSet<string>();
}
