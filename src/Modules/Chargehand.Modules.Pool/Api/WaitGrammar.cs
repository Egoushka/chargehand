using System.Globalization;
using System.Text.RegularExpressions;

namespace Chargehand.Modules.Pool.Api;

public enum WaitKind
{
    Pr,
    Run,
    Train,
    Deploy,
    Child,
    Session,
    Http,
    File,
}

public enum PrWant
{
    Merged,
    Green,
    Red,
}

/// <summary>One wait condition parsed from its canonical <c>kind:key</c> text (the wheelhouse grammar in <c>packages/daemon/src/waits.ts</c>).</summary>
/// <param name="Repo">An explicit <c>owner/name</c>; null means the waiting item's repository.</param>
/// <param name="Id">Run id, child or session id, or the deploy sha or <c>deploy/</c> tag.</param>
public sealed record WaitSpec(
    WaitKind Kind,
    int Number = 0,
    string? Repo = null,
    PrWant Want = PrWant.Merged,
    string? Id = null,
    string? Url = null,
    int Status = 200,
    string? Path = null,
    int? By = null);

/// <summary>The canonical wait grammar (ADR 0106): <c>pr:[owner/repo#]N [merged|green|red]</c>, <c>run:ID [done]</c>, <c>train:N [merged]</c>,
/// <c>deploy:(4-40 hex|deploy/tag) [live]</c>, <c>child:ID [done]</c>, <c>session:ID [done]</c>, <c>http:URL [STATUS]</c> and <c>file:/abs/path [by:PID]</c>.
/// Legacy <c>merge:owner/repo#N</c> reads as a merged <c>pr</c>, and legacy <c>run:owner/repo#N</c> keeps its repository override.</summary>
public static partial class WaitGrammar
{
    public const string Invalid = "no probe watches this condition; use kind and key such as pr:owner/repo#N merged, run:ID done, train:N merged, deploy:SHA live, child:ID done, session:ID done, http:URL STATUS or file:/path by:PID";

    public static WaitSpec? Parse(WaitCondition condition) =>
        condition.Kind is null || condition.Key is null ? null : Parse(condition.Kind, condition.Key);

    public static WaitSpec? Parse(string kind, string key)
    {
        var k = kind.Trim();
        if (k.Length == 0)
            return null;
        if (k.Equals("merge", StringComparison.OrdinalIgnoreCase))
            return ParseText("pr:" + key.Trim());
        if (k.Equals("run", StringComparison.OrdinalIgnoreCase) && LegacyRun().Match(key.Trim()) is { Success: true } legacy)
            return new WaitSpec(WaitKind.Run, Repo: legacy.Groups["r"].Value, Id: legacy.Groups["n"].Value);
        return ParseText($"{k}:{key.Trim()}");
    }

    private static WaitSpec? ParseText(string raw)
    {
        var text = raw.Trim();
        if (PrShape().Match(text) is { Success: true } pr)
            return new WaitSpec(WaitKind.Pr,
                Number: int.Parse(pr.Groups["n"].Value, CultureInfo.InvariantCulture),
                Repo: pr.Groups["r"].Success ? pr.Groups["r"].Value : null,
                Want: pr.Groups["w"].Value.ToLowerInvariant() switch { "green" => PrWant.Green, "red" => PrWant.Red, _ => PrWant.Merged });
        if (RunShape().Match(text) is { Success: true } run)
            return new WaitSpec(WaitKind.Run, Id: run.Groups["id"].Value);
        if (TrainShape().Match(text) is { Success: true } train)
            return new WaitSpec(WaitKind.Train, Number: int.Parse(train.Groups["n"].Value, CultureInfo.InvariantCulture));
        if (DeployShape().Match(text) is { Success: true } deploy)
            return new WaitSpec(WaitKind.Deploy, Id: deploy.Groups["id"].Value);
        if (ChildShape().Match(text) is { Success: true } child)
            return new WaitSpec(WaitKind.Child, Id: child.Groups["id"].Value);
        if (SessionShape().Match(text) is { Success: true } session)
            return new WaitSpec(WaitKind.Session, Id: session.Groups["id"].Value);
        if (HttpShape().Match(text) is { Success: true } http)
            return new WaitSpec(WaitKind.Http, Url: http.Groups["url"].Value,
                Status: http.Groups["status"].Success ? int.Parse(http.Groups["status"].Value, CultureInfo.InvariantCulture) : 200);
        if (FileShape().Match(text) is { Success: true } file && !ParentSegment().IsMatch(file.Groups["path"].Value))
            return new WaitSpec(WaitKind.File, Path: file.Groups["path"].Value,
                By: file.Groups["by"].Success ? int.Parse(file.Groups["by"].Value, CultureInfo.InvariantCulture) : null);
        return null;
    }

    [GeneratedRegex(@"\A(?<r>[A-Za-z0-9_.-]{1,100}/[A-Za-z0-9_.-]{1,100})#(?<n>[0-9]{1,20})\z", RegexOptions.CultureInvariant)]
    private static partial Regex LegacyRun();

    [GeneratedRegex(@"\Apr\s*:\s*(?:(?<r>[A-Za-z0-9_.-]{1,100}/[A-Za-z0-9_.-]{1,100})#)?(?<n>[0-9]{1,7})(?:\s+(?<w>merged|green|red))?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PrShape();

    [GeneratedRegex(@"\Arun\s*:\s*(?<id>[0-9]{1,20})(?:\s+done)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RunShape();

    [GeneratedRegex(@"\Atrain\s*:\s*(?<n>[0-9]{1,7})(?:\s+merged)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrainShape();

    [GeneratedRegex(@"\Adeploy\s*:\s*(?<id>[0-9a-f]{4,40}|deploy/[A-Za-z0-9_-]+)(?:\s+live)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeployShape();

    [GeneratedRegex(@"\Achild\s*:\s*(?<id>[A-Za-z0-9_-]{1,64})(?:\s+done)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChildShape();

    [GeneratedRegex(@"\Asession\s*:\s*(?<id>[A-Za-z0-9_-]{1,64})(?:\s+done)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SessionShape();

    [GeneratedRegex(@"\Ahttp\s*:\s*(?<url>https?://[^\s\x00-\x1f]{1,500}?)(?:\s+(?<status>[1-5][0-9][0-9]))?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HttpShape();

    [GeneratedRegex(@"\Afile\s*:\s*(?<path>/[^\x00-\x1f]{0,500}?)(?:\s+by\s*:\s*(?<by>[0-9]{1,9}))?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FileShape();

    [GeneratedRegex(@"(^|/)\.\.(/|$)", RegexOptions.CultureInvariant)]
    private static partial Regex ParentSegment();
}
