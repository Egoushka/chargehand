namespace Chargehand.Modules.Landing.Api;

/// <summary>A landing as ledger fields and back. Writing and reading sit together: a field that is written but not read back is lost on a restart.</summary>
internal static class LandingRows
{
    public static Dictionary<string, string[]> Fields(LandSubmission sub) => new()
    {
        ["head"] = [sub.Head],
        ["incident"] = [sub.Incident && !sub.Machinery ? "1" : "0"],
        ["machinery"] = [sub.Machinery ? "1" : "0"],
        ["revert"] = [sub.IsRevert ? "1" : "0"],
        ["check_id"] = [.. sub.Checks.Select(c => c.Id)],
        ["check_cmd"] = [.. sub.Checks.Select(c => c.Command)],
        ["board_item"] = [sub.BoardItemId ?? ""],
        ["derive_id"] = [.. (sub.Derive ?? []).Select(c => c.Id)],
        ["derive_cmd"] = [.. (sub.Derive ?? []).Select(c => c.Command)],
        ["status_id"] = [.. sub.Statuses.Select(c => c.Id)],
        ["status_cmd"] = [.. sub.Statuses.Select(c => c.Command)],
    };

    public static LandSubmission Submission(Dictionary<string, string[]> r)
    {
        string[] Many(string k) => r.TryGetValue(k, out var v) ? v : [];
        string One(string k) => Many(k).FirstOrDefault() ?? "";
        // The ledger reads an empty list back as one empty string: that is no check, not a check without a name.
        List<LandingCheck> Commands(string kind) =>
            [.. Many(kind + "_id").Zip(Many(kind + "_cmd"), (id, cmd) => new LandingCheck(id, cmd)).Where(c => c.Id.Length > 0 || c.Command.Length > 0)];
        var derive = Commands("derive");
        return new LandSubmission(One("repo"), One("id"), One("head"), Commands("check"), One("incident") == "1", One("revert") == "1",
            One("board_item") is { Length: > 0 } item ? item : null, derive.Count > 0 ? derive : null)
        {
            Machinery = One("machinery") == "1",
            // A row written before statuses were saved has none: its landing is pushed without them, and a repository that requires them holds it until it is submitted again.
            Statuses = Commands("status"),
        };
    }

    public static Dictionary<string, string[]> Fields(LandResult r) => new()
    {
        ["outcome"] = [r.Outcome.ToString().ToLowerInvariant()],
        ["reason"] = [r.Reason],
        ["commit"] = [r.Commit ?? ""],
        ["files"] = [.. r.Files],
        ["other_change"] = [r.OtherChange],
        ["failed_tests"] = [.. r.FailedTests],
        ["excluded"] = [.. r.Excluded],
        ["detail"] = [r.Detail],
        ["test_runs"] = [r.TestRuns.ToString(System.Globalization.CultureInfo.InvariantCulture)],
        ["mirror"] = [r.Mirror],
        ["base"] = [r.Base ?? ""],
        ["tests_ran"] = [r.TestsRan switch { true => "true", false => "false", null => "" }],
    };

    public static LandResult Result(string id, Dictionary<string, string[]> r)
    {
        string One(string k) => r.TryGetValue(k, out var v) ? v[0] : "";
        string[] Many(string k) => r.TryGetValue(k, out var v) ? [.. v.Where(x => x.Length > 0)] : [];
        var commit = One("commit");
        var baseCommit = One("base");
        return new LandResult(id, Enum.Parse<LandOutcome>(One("outcome"), ignoreCase: true), One("reason"), commit.Length > 0 ? commit : null, Many("files"), One("other_change"),
            Many("failed_tests"), Many("excluded"), One("detail"), int.Parse(One("test_runs"), System.Globalization.CultureInfo.InvariantCulture), One("mirror"))
        {
            Base = baseCommit.Length > 0 ? baseCommit : null,
            TestsRan = bool.TryParse(One("tests_ran"), out var ran) ? ran : null,
        };
    }
}
