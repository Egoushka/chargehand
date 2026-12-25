using System.Globalization;
using System.Text.RegularExpressions;

namespace Chargehand.Modules.Landing.Api;

/// <summary>What a check's output says about its own work, read from the whole output: the test files <c>ws test</c> selected, took from its store and ran, and how
/// long its load gate held it. A number no line states is null, never 0. <paramref name="Files"/> is <c>counted</c>, <c>warm-tree</c> (the whole run was skipped
/// and no line counts it) or <c>unknown</c>.</summary>
internal sealed partial record CheckOutput(string Files, int? Selected, int? Reused, int? Ran, int? GateSeconds)
{
    public static CheckOutput Unknown { get; } = new("unknown", null, null, null, null);

    public static CheckOutput Read(string text)
    {
        var gate = Last(Gate(), text) is { } g ? Number(g, 1) : null;
        if (Last(Counts(), text) is { } c)     // the one line made for this: it stands alone
            return new("counted", Number(c, 1), Number(c, 2), Number(c, 3), gate);
        if (Warm().IsMatch(text))
            return new("warm-tree", null, null, null, gate);
        var cached = Last(Cached(), text);
        var total = Last(PassLine(), text) ?? cached;
        if (total is null)
            return Unknown with { GateSeconds = gate };
        var selected = Number(total, 2);
        var reused = cached is null ? 0 : Number(cached, 1);     // ws test prints that line only when something was reused
        return new("counted", selected, reused, selected - reused, gate);
    }

    private static Match? Last(Regex line, string text) => line.Matches(text).LastOrDefault();

    private static int? Number(Match m, int group) => int.TryParse(m.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    [GeneratedRegex(@"^ws test counts: selected=([0-9]+) reused=([0-9]+) run=([0-9]+)", RegexOptions.Multiline)]
    private static partial Regex Counts();

    [GeneratedRegex(@"^warm: this exact tree passed", RegexOptions.Multiline)]
    private static partial Regex Warm();

    [GeneratedRegex(@"^([0-9]+) of ([0-9]+) test files pass", RegexOptions.Multiline)]
    private static partial Regex PassLine();

    [GeneratedRegex(@"^cached ([0-9]+) of ([0-9]+) test files from the store", RegexOptions.Multiline)]
    private static partial Regex Cached();

    [GeneratedRegex(@"^load-gate: admitted after ([0-9]+)(?:\.[0-9]+)?s", RegexOptions.Multiline)]
    private static partial Regex Gate();
}
