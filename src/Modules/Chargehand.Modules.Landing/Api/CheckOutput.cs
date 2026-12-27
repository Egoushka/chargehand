using System.Globalization;
using System.Text.RegularExpressions;

namespace Chargehand.Modules.Landing.Api;

/// <summary>What a check's output says about its own work, read from the whole output: the test files <c>ws test</c> selected, took from its store and ran, and how
/// long its load gate held it. A number no line states is null, never 0. <paramref name="Files"/> is <c>counted</c>, <c>warm-tree</c> (the whole run was skipped
/// and no line counts it) or <c>unknown</c>.</summary>
internal sealed partial record CheckOutput(string Files, int? Selected, int? Reused, int? Ran, int? GateSeconds)
{
    public static CheckOutput Unknown { get; } = new("unknown", null, null, null, null);

    /// <summary>Whether the check had at least one test to answer for, run now or taken from the store; null when the output does not say.</summary>
    public bool? TestsRan { get; private init; }

    /// <summary>The check ended at a failure and left tests unrun, as LAND_STOP_EARLY lets it: it says nothing about those.</summary>
    public bool StoppedEarly { get; private init; }

    /// <summary>The check ran only the names it was given in LAND_FAILED: it says nothing about any other.</summary>
    public bool OnlyFailedRan { get; private init; }

    /// <summary>The summary lines of every test runner the check ran, as printed: they carry the executed, failed and skipped counts.</summary>
    public IReadOnlyList<string> Summaries { get; private init; } = [];

    /// <summary>Every line that says something was not run.</summary>
    public IReadOnlyList<string> Skips { get; private init; } = [];

    /// <summary>The <c>WHEELHOUSE_BUILD</c> the check ran with: the one value of its environment that is kept.</summary>
    public string? Build { get; init; }

    public static CheckOutput Read(string text) => Numbers(text) with
    {
        TestsRan = AnyTest(text),
        StoppedEarly = Stopped().IsMatch(text),
        OnlyFailedRan = Only().IsMatch(text),
        Summaries = Lines(CountLine(), text),
        Skips = Lines(SkipLine(), text),
    };

    private const int MostLines = 200;
    private const int LineLimit = 300;

    /// <summary>The matching lines, trimmed. A ledger row stays bounded, and what was left out is counted.</summary>
    private static List<string> Lines(Regex line, string text)
    {
        var all = line.Matches(text).Select(m => m.Value.Trim()).ToList();
        var kept = all.Take(MostLines).Select(l => l.Length > LineLimit ? l[..LineLimit] : l).ToList();
        if (all.Count > MostLines)
            kept.Add($"({all.Count - MostLines} more lines not kept)");
        return kept;
    }

    [GeneratedRegex(@"^[ \t]*(?:(?:Passed|Failed)![ \t]+-[ \t]+Failed:|test result: |Ran [0-9]+ tests? in |[ℹ#] (?:tests|pass|skipped) [0-9]|Tests[ \t]+[0-9]+ |ws test counts: |[0-9]+ of [0-9]+ test files pass).*$", RegexOptions.Multiline)]
    private static partial Regex CountLine();

    [GeneratedRegex(@"^.*(?:\bSKIP(?:PED)?\b|skipped '|\(skipped=[1-9]).*$|^[ \t]*(?:skip|Skipped|﹣)[ \t]+[^ \t:\r\n].*$", RegexOptions.Multiline)]
    private static partial Regex SkipLine();

    [GeneratedRegex(@"^stopped early: ", RegexOptions.Multiline)]
    private static partial Regex Stopped();

    [GeneratedRegex(@"^only LAND_FAILED ran: ", RegexOptions.Multiline)]
    private static partial Regex Only();

    /// <summary>One check may call the test tool more than once, so one call that selected a test is enough and "none" needs every call to say so.</summary>
    private static bool? AnyTest(string text)
    {
        var selected = Counts().Matches(text).Select(m => Number(m, 1)).Concat(PassLine().Matches(text).Select(m => Number(m, 2))).ToList();
        if (selected.Any(n => n > 0))
            return true;
        return selected.Count > 0 || NoTest().IsMatch(text) ? false : null;
    }

    private static CheckOutput Numbers(string text)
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

    [GeneratedRegex(@"\bno test file is affected\b|^No test files found", RegexOptions.Multiline)]
    private static partial Regex NoTest();

    [GeneratedRegex(@"^cached ([0-9]+) of ([0-9]+) test files from the store", RegexOptions.Multiline)]
    private static partial Regex Cached();

    [GeneratedRegex(@"^load-gate: admitted after ([0-9]+)(?:\.[0-9]+)?s", RegexOptions.Multiline)]
    private static partial Regex Gate();
}
