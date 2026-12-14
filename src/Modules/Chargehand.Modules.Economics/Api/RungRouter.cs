using System.Text.RegularExpressions;

namespace Chargehand.Modules.Economics.Api;

/// <summary>What a caller says about one task: its words, its tags, its work kind, where it runs, the owner's pin and a class a free reader named when the words could not.</summary>
public sealed record RungAsk(string? Title, string? Text, IReadOnlyList<string>? Tags, string? Kind, string? Cwd, IReadOnlyList<string>? Paths, string? Pin, string? PinClass, string? Classified);

/// <summary>Why a paid answer stands where a free one was wanted: <c>refused-by-fence</c>, <c>class-is-earned</c>, <c>no-free-model-for-class</c> or <c>exhausted</c>.</summary>
public sealed record RungFallback(string Why, string To);

/// <summary>The decision: the engine rung (<c>free</c>, <c>haiku</c>, <c>sonnet</c>, <c>opus</c>), the class, why, and who decided (<c>override</c>, <c>tag</c>, <c>rules</c>, <c>classifier</c>, <c>learned</c>).
/// <paramref name="Undecided"/> is true when no kind, tag or opening word told the class.</summary>
public sealed record RungDecision(string Engine, string Class, string Why, string By, bool Pinned, int? Steps, string? FreeTask, string? Tier, bool Undecided, RungFallback? Fallback);

/// <summary>The engine rung for one task (the board's router, moved here): a pin, a tag rule, the class from the work kind, a tag or the words, then what outcomes taught, then the owner's intake rules. Pure: it reads <see cref="RungData"/> and the ask.</summary>
public static partial class RungRouter
{
    /// <summary>The ladder is the product's own four rungs, cheapest first; it is what "step up" and a cap mean.</summary>
    public static readonly IReadOnlyList<string> Ladder = ["free", "haiku", "sonnet", "opus"];

    public static bool IsEngine(string? v) => v is not null && Ladder.Contains(v);

    /// <summary>An engine of the ladder or one the policy names beyond it.</summary>
    public static bool IsEngine(RungData d, string? v) => IsEngine(v) || (v is not null && d.Engines.Contains(v));

    private static bool Off(RungData d, string engine) => d.ModelShare.TryGetValue(engine, out var share) && share <= 0;

    [GeneratedRegex(@"(^|[\\/])(Projects[\\/])?work[\\/]")]
    private static partial Regex WorkPlace();

    /// <summary>A work item: the tag <c>work</c>, or a <c>work/</c> folder as its place or one of its paths. Work never goes to a hosted free model.</summary>
    public static bool IsWork(RungAsk a) =>
        (a.Tags ?? []).Contains("work") || (!string.IsNullOrEmpty(a.Cwd) && WorkPlace().IsMatch(a.Cwd)) || (a.Paths ?? []).Any(p => WorkPlace().IsMatch(p));

    public static string KeyOf(string? kind, string cls) => string.IsNullOrEmpty(kind) ? $"class:{cls}" : $"kind:{kind}";

    /// <summary>Null when the data has no classes to decide from (no policy was put).</summary>
    public static RungDecision? Decide(RungData d, RungAsk a)
    {
        if (!d.Classes.ContainsKey(d.Route.DefaultClass))
            return null;
        var r = Core(d, a);
        var rules = d.Rules.Select(Parse).OfType<Rule>().ToList();
        return rules.Count == 0 || r.Pinned || r.By == "tag" ? r : Capped(d, a, rules, Avoided(d, a, rules, Used(d, a, rules, r)));
    }

    private static bool Hit(RungAsk a, Rule x) => x.Scope is null || (a.Tags ?? []).Contains(x.Scope) || a.Kind == x.Scope;

    private static RungDecision Used(RungData d, RungAsk a, List<Rule> rules, RungDecision r)
    {
        var use = rules.Where(x => x.Verb == "use" && Hit(a, x)).OrderByDescending(x => x.Scope is null ? 0 : 1).FirstOrDefault();
        if (use is null)
            return r;
        if (use.Engine == r.Engine)
            return With(d, a, r, r.Engine, $"{r.Why}; {Q(use)} agrees", r.By);
        return use.Engine == "free" && IsWork(a)
            ? With(d, a, r, r.Engine, $"{r.Why}; {Q(use)} asks for free, but work items never go to a hosted free model", r.By)
            : With(d, a, r, use.Engine, $"{Q(use)}: {use.Engine}", "rules");
    }

    private static RungDecision Avoided(RungData d, RungAsk a, List<Rule> rules, RungDecision o) =>
        rules.FirstOrDefault(x => x.Verb == "avoid" && Hit(a, x) && x.Engine == o.Engine) is { } no
            ? With(d, a, o, AvoidTo[no.Engine], $"{o.Why}; {Q(no)} says never {no.Engine}, so {AvoidTo[no.Engine]}", "rules")
            : o;

    private static RungDecision Capped(RungData d, RungAsk a, List<Rule> rules, RungDecision o) =>
        rules.FirstOrDefault(x => x.Verb == "cap" && Hit(a, x) && Ladder.ToList().IndexOf(o.Engine) > Ladder.ToList().IndexOf(x.Engine)) is { } cap
            ? With(d, a, o, cap.Engine, $"{o.Why}; {Q(cap)} caps at {cap.Engine}", "rules")
            : o;

    private static string Q(Rule x) => $"intake rule \"{x.Text}\"";

    private static RungDecision With(RungData d, RungAsk a, RungDecision b, string engine, string why, string by)
    {
        var info = RungClassifier.Info(d, b.Class);
        var (task, tier) = engine == "free" ? (info?.FreeTask is { Length: > 0 } t ? t : "ask", TierOf(d, a)) : (null, null);
        return b with { Engine = engine, Why = why, By = by, FreeTask = task, Tier = tier };
    }

    private static string TierOf(RungData d, RungAsk a) => a.Kind is { } k && d.Kinds.TryGetValue(k, out var kind) && kind.Data == "public" ? "public" : "private";

    private static string Base(RungData d, string cls, bool noFree)
    {
        var c = RungClassifier.Info(d, cls)!;
        if (!c.Tagged && c.FreeFirst && c.FreeTask.Length > 0 && !noFree)
            return "free";
        var start = c.Chain.Count > 0 && IsEngine(d, c.Chain[0]) && c.Chain[0] != "free" ? c.Chain[0] : c.Tagged ? "opus" : "sonnet";
        return Off(d, start) ? Next(d, c.Chain, start) : start;
    }

    /// <summary>What a class starts on when its first engine is off: the next engine of its own chain that is on, else the next rung down the ladder that is on, else the engine itself (the door never refuses a task).</summary>
    private static string Next(RungData d, IReadOnlyList<string> chain, string off)
    {
        var after = chain.SkipWhile(e => e != off).Skip(1).FirstOrDefault(e => IsEngine(d, e) && e != "free" && !Off(d, e));
        if (after is not null)
            return after;
        var below = Ladder.Take(Math.Max(0, Ladder.ToList().IndexOf(off))).Reverse().FirstOrDefault(e => e != "free" && !Off(d, e));
        return below ?? off;
    }

    private static RungDecision Make(RungData d, RungAsk a, bool work, string engine, string cls, string why, string by, bool pinned = false, int? steps = null, bool undecided = false)
    {
        var (e, w) = (engine, why);
        if (e == "free" && work)
        {
            var b = Base(d, cls, true);
            (e, w) = (b == "free" ? "sonnet" : b, why + "; work items never go to a hosted free model, so " + (b == "free" ? "sonnet" : b));
        }
        var info = RungClassifier.Info(d, cls);
        var (task, tier) = e == "free" ? (info?.FreeTask is { Length: > 0 } t ? t : "ask", TierOf(d, a)) : (null, null);
        return new(e, cls, w, by, pinned, steps, task, tier, undecided, null);
    }

    private static (string Cls, string Why, bool Undecided) ClassOf(RungData d, RungAsk a, string text)
    {
        var kind = a.Kind is { Length: > 0 } k && d.Kinds.TryGetValue(k, out var found) ? found : null;
        var t = RungClassifier.Classify(d, a.Title, text);
        var textHit = t.Why != RungClassifier.FallthroughWhy && !t.Why.StartsWith("build verb", StringComparison.Ordinal);
        if (kind is { ModelClass.Length: > 0 } && RungClassifier.Info(d, kind.ModelClass) is { } kc)
        {
            if (!kc.Tagged && textHit && t.Class != kind.ModelClass && RungClassifier.Info(d, t.Class) is { Tagged: false })
                return (t.Class, $"kind {a.Kind} is {kind.ModelClass}, the words say {t.Class} ({t.Why})", false);
            return (kind.ModelClass, $"kind {a.Kind} is class {kind.ModelClass}", false);
        }
        if ((a.Tags ?? []).FirstOrDefault(d.Classes.ContainsKey) is { } tagClass)
            return (tagClass, $"tag {tagClass} names the class", false);
        if (textHit)
            return (t.Class, t.Why, false);
        if (a.Classified is { } c && RungClassifier.Info(d, c) is not null)
            return (c, $"a free model read the task and said {c}", false);
        return (d.Route.DefaultClass, $"{t.Why}; no kind, tag or opening word told the class", true);
    }

    private static RungDecision Core(RungData d, RungAsk a)
    {
        var work = IsWork(a);
        var (cls, why, undecided) = ClassOf(d, a, string.Join("\n", new[] { a.Title ?? "", a.Text ?? "" }));
        if (Fixed(d, a, work, cls) is { } fixedBy)
            return fixedBy;
        var start = Base(d, cls, work);
        why += Reasons(d, cls, work, start);
        var ladder = Ladder.ToList();
        var steps = start == "opus" || !ladder.Contains(start) ? 0 : d.Up.GetValueOrDefault(KeyOf(a.Kind, cls));
        var engine = steps == 0 ? start : ladder[Math.Min(ladder.IndexOf(start) + steps, Math.Max(ladder.IndexOf("sonnet"), ladder.IndexOf(start)))];
        var learned = engine != start;
        var by = learned ? "learned" : a.Classified is not null && why.StartsWith("a free model", StringComparison.Ordinal) ? "classifier" : "rules";
        var r = Make(d, a, work, engine, cls, learned ? $"{why}; {start} failed on similar items, so {engine}" : why, by, steps: learned ? steps : null, undecided: undecided);
        return r with { Fallback = FallbackOf(d, r, work) };
    }

    private static string Reasons(RungData d, string cls, bool work, string start)
    {
        var why = "";
        if (Base(d with { ModelShare = new Dictionary<string, double>() }, cls, work) is { } wanted && wanted != start)
            why += $"; {wanted} is off by its share, so {start}";
        if (work && Base(d, cls, false) == "free")
            why += $"; work items never go to a hosted free model, so {start}";
        return why;
    }

    /// <summary>The two decisions nothing else may overrule: the owner's pin, and a tag the owner pinned to an engine.</summary>
    private static RungDecision? Fixed(RungData d, RungAsk a, bool work, string cls)
    {
        if (IsEngine(d, a.Pin))
            return Make(d, a, work, a.Pin!, a.PinClass is { } pc && d.Classes.ContainsKey(pc) ? pc : cls, $"pinned by you: {a.Pin}", "override", pinned: true);
        var tagHit = (a.Tags ?? []).FirstOrDefault(t => d.Tags.TryGetValue(t, out var e) && IsEngine(d, e));
        if (tagHit is null)
            return null;
        var engine = d.Tags[tagHit];
        return engine == "opus" && RungClassifier.Info(d, cls) is not { Tagged: true } ? null : Make(d, a, work, engine, cls, $"rule on tag {tagHit}: {engine}", "tag");
    }

    private static RungFallback? FallbackOf(RungData d, RungDecision r, bool work)
    {
        if (r.Engine == "free" || r.By is "override" or "tag" || RungClassifier.Info(d, r.Class) is not { } c)
            return null;
        if (work && c.FreeFirst && c.FreeTask.Length > 0)
            return new("refused-by-fence", r.Engine);
        if (c.Tagged)
            return new("class-is-earned", r.Engine);
        if (!c.FreeFirst)
            return null;
        if (c.FreeTask.Length == 0)
            return new("no-free-model-for-class", r.Engine);
        return r.By == "learned" ? new("exhausted", r.Engine) : null;
    }

    private static readonly Dictionary<string, string> AvoidTo = new() { ["free"] = "haiku", ["haiku"] = "sonnet", ["sonnet"] = "haiku", ["opus"] = "sonnet" };

    /// <summary>An intake rule that names an engine: "always use opus for #design", "never free", "at most sonnet for chore". The scope is a tag or a work kind; none means every task.</summary>
    internal sealed record Rule(string Text, string Verb, string Engine, string? Scope);

    [GeneratedRegex(@"\b(free|haiku|sonnet|opus)\b", RegexOptions.IgnoreCase)]
    private static partial Regex EngineWord();

    [GeneratedRegex(@"#([A-Za-z0-9][\w-]*)")]
    private static partial Regex HashScope();

    [GeneratedRegex(@"\bfor\s+(?:tag\s+|kind\s+)?([A-Za-z0-9][\w-]*)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ForScope();

    [GeneratedRegex(@"\b(?:more than|above|beyond|over|past|higher than)\s+(?:the\s+)?(?:free|haiku|sonnet|opus)\b|\b(?:at most|up to|no more than|max(?:imum)?)\s+(?:free|haiku|sonnet|opus)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CapWords();

    [GeneratedRegex(@"^\s*(never|stop|don'?t ever)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AvoidWords();

    internal static Rule? Parse(string text)
    {
        if (EngineWord().Match(text) is not { Success: true } m)
            return null;
        var engine = m.Groups[1].Value.ToLowerInvariant();
        var scopeMatch = HashScope().Match(text);
        if (!scopeMatch.Success)
            scopeMatch = ForScope().Match(text);
        var scope = scopeMatch.Success ? scopeMatch.Groups[1].Value.ToLowerInvariant() : null;
        var verb = CapWords().IsMatch(text) ? "cap" : AvoidWords().IsMatch(text) ? "avoid" : "use";
        return new(text, verb, engine, scope is not null && scope != engine ? scope : null);
    }
}
