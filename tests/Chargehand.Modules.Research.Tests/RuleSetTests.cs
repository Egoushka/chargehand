using Chargehand.Modules.Research.Api;

namespace Chargehand.Modules.Research.Tests;

public class RuleSetTests
{
    private static string Row(string id, string scope = "") => $"[[rule]]\nid = \"{id}\"\ntext = \"Text of {id}.\"\nwhy = \"w\"\nsource = \"agent\"\nenforced_by = \"none\"\nmissing = \"m\"\n{scope}\n";

    private static IEnumerable<string> Ids(string toml, params string[] paths) => RuleSet.Parse(toml).For(paths).Rules.Select(r => r.Id);

    [Theory]
    [InlineData("src/**", "src/a.cs", true)]
    [InlineData("src/**", "src/deep/er/a.cs", true)]
    [InlineData("src/**", "docs/a.md", false)]
    [InlineData("src/**", "src", false)]
    [InlineData("**/*.cs", "a.cs", true)]
    [InlineData("**/*.cs", "src/x/a.cs", true)]
    [InlineData("**/*.cs", "src/a.md", false)]
    [InlineData("**/a.cs", "xa.cs", false)]
    [InlineData("src/*.cs", "src/a.cs", true)]
    [InlineData("src/*.cs", "src/x/a.cs", false)]
    [InlineData("src/?.cs", "src/a.cs", true)]
    [InlineData("./src/**", "src\\a.cs", true)]
    public void Globs_match_repository_relative_paths(string glob, string path, bool expected) =>
        Assert.Equal(expected, RuleGlob.Matches(glob, path));

    [Fact]
    public void A_path_scope_selects_on_a_matching_path_and_an_empty_scope_always_applies()
    {
        var toml = Row("src", "scope = { paths = [\"src/**\", \"tests/**\"] }") + Row("docs", "[rule.scope]\npaths = [\"docs/**\"]") + Row("all");

        Assert.Equal(["src", "all"], Ids(toml, "src/a.cs"));
        Assert.Equal(["docs", "all"], Ids(toml, "docs/x.md"));
        Assert.Equal(["src", "docs", "all"], Ids(toml, "tests/t.cs", "docs/x.md"));
        Assert.Equal(["all"], RuleSet.Parse(toml).For(null).Rules.Select(r => r.Id));
    }

    [Fact]
    public void A_scope_of_commands_alone_is_not_chosen_by_paths() =>
        Assert.Equal(["all"], Ids(Row("cmd", "scope = { commands = [\"forge\"] }") + Row("all"), "src/a.cs"));

    [Fact]
    public void Reads_multiline_strings_comments_and_fields_it_does_not_use()
    {
        var toml = "# a comment\n[[rule]]\nid = \"m\" # trailing\ntext = \"\"\"\nLine one\nline \\\"two\\\"\n\"\"\"\nwhy = 'literal'\ndate = 2026-12-15\nn = 3\ntargets = [\n  \"a\",\n  \"b\",\n]\n[other]\nx = 1\n";

        var rule = Assert.Single(RuleSet.Parse(toml).Rules);

        Assert.Equal("m", rule.Id);
        Assert.Equal("Line one\nline \"two\"\n", rule.Text);
    }

    [Theory]
    [InlineData("[[rule]]\nid = \"a\"\n")]
    [InlineData("[[rule]]\nid = \"a\"\ntext = \"t\"\n[[rule]]\nid = \"a\"\ntext = \"u\"\n")]
    [InlineData("[[rule]]\nid = \"a\"\ntext = \"t\n")]
    [InlineData("[[rule]]\nid\n")]
    public void A_malformed_file_is_refused(string toml) => Assert.Throws<FormatException>(() => RuleSet.Parse(toml));

    [Fact]
    public void An_empty_path_loads_no_rules() => Assert.Empty(RuleSet.Load(null).For(["src/a.cs"]).Rules);

    [Fact]
    public void The_instruction_is_one_line_per_rule_and_the_blocks_are_named_by_id()
    {
        var selection = RuleSet.Parse(Row("one") + Row("two")).For([]);

        Assert.Equal("Rules that apply to this task:\n- [one] Text of one.\n- [two] Text of two.", selection.Instruction);
        Assert.Equal(["rule/one", "rule/two"], selection.Blocks.Select(b => b.Name));
        Assert.Null(RuleSelection.None.Instruction);
    }

    [Theory]
    [InlineData("scope = \"src/**\"")]
    [InlineData("scope = { path = [\"src/**\"] }")]
    [InlineData("scope = { paths = \"src/**\" }")]
    [InlineData("scope = { paths = [\"\"] }")]
    public void A_scope_that_is_not_paths_and_commands_lists_is_refused_not_read_as_no_scope(string scope) =>
        Assert.Throws<FormatException>(() => RuleSet.Parse(Row("r", scope)));

    [Theory]
    [InlineData("scope = { paths = [\"src/**\", \"docs/**\" }")]
    [InlineData("scope = { paths = [\"src/**\" ")]
    public async Task A_row_with_a_bracket_that_never_closes_ends_in_an_error_not_a_loop(string scope)
    {
        var parsing = Task.Run(() => Record.Exception(() => RuleSet.Parse(Row("r", scope))));

        var first = await Task.WhenAny(parsing, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.Same(parsing, first);
        Assert.IsType<FormatException>(await parsing);
    }
}
