using Chargehand.Config;
using Chargehand.Contracts;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Tests;

/// <summary>Rules-as-rows slice 4 (ADR 0112): the profile's rules file reaches the worker's instructions and prompt_chain. All rows here are synthetic.</summary>
public class RuleRowsRunTests
{
    private const string Rules = """
        [[rule]]
        id = "src-rule"
        text = "Keep every function under twenty lines."
        scope = { paths = ["src/**"] }
        why = "synthetic"
        source = "agent"
        enforced_by = "none"
        missing = "a size check"

        [[rule]]
        id = "docs-rule"
        text = "Write docs in plain words."
        scope = { paths = ["docs/**"] }
        why = "synthetic"
        source = "agent"
        enforced_by = "none"
        missing = "a prose check"

        [[rule]]
        id = "everywhere-rule"
        text = "Say what you did not check."
        why = "synthetic"
        source = "agent"
        enforced_by = "none"
        missing = "a report check"
        """;

    private static async Task<(ResultContract Result, ScriptedRuntime Runtime)> Run(string? rulesToml, IReadOnlyList<string>? paths)
    {
        using var root = new TempDir();
        var repo = Runs.GitRepo(root.Path);
        string? rulesFile = null;
        if (rulesToml is not null)
            File.WriteAllText(rulesFile = Path.Combine(root.Path, "rules.toml"), rulesToml);
        var runtime = new ScriptedRuntime(Runs.WorkerReply);
        var orchestrator = new Orchestrator(Runs.Profile(root.Path) with { RulesFile = rulesFile }, runtime, "2.0.16", Repo.Root,
            new JsonlRunLog(Path.Combine(root.Path, "log.jsonl")), new Dictionary<string, int>());
        var request = Runs.CheapRequest(repo);
        var result = await orchestrator.RunAsync(request with { Context = request.Context with { Paths = paths } }, CancellationToken.None);
        return (result, runtime);
    }

    [Fact]
    public async Task A_task_touching_src_gets_the_src_rule_and_the_unscoped_rule_but_not_the_docs_rule()
    {
        var (result, runtime) = await Run(Rules, ["src/a.cs"]);

        Assert.Equal(ResultStatus.Completed, result.Status);
        var names = result.PromptChain.Blocks.Select(b => b.Name).ToList();
        Assert.Contains("rule/src-rule", names);
        Assert.Contains("rule/everywhere-rule", names);
        Assert.DoesNotContain("rule/docs-rule", names);
        Assert.All(result.PromptChain.Blocks.Where(b => b.Name.StartsWith("rule/", StringComparison.Ordinal)), b => Assert.Equal(BlockSource.Runtime, b.Source));
        var rules = Assert.Single(runtime.Instructions, i => i.Key == "chargehand-rules").Value;
        Assert.Contains("[src-rule] Keep every function under twenty lines.", rules);
        Assert.DoesNotContain("docs-rule", rules, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_task_with_no_paths_gets_only_the_unscoped_rule()
    {
        var (result, _) = await Run(Rules, null);

        Assert.Equal(["rule/everywhere-rule"], result.PromptChain.Blocks.Where(b => b.Name.StartsWith("rule/", StringComparison.Ordinal)).Select(b => b.Name));
    }

    [Fact]
    public async Task Without_a_rules_file_the_chain_and_instructions_are_unchanged()
    {
        var (without, runtime) = await Run(null, ["src/a.cs"]);

        Assert.DoesNotContain(without.PromptChain.Blocks, b => b.Name.StartsWith("rule/", StringComparison.Ordinal));
        Assert.DoesNotContain(runtime.Instructions, i => i.Key == "chargehand-rules");
    }

    [Fact]
    public async Task A_rules_file_that_does_not_parse_fails_the_run_instead_of_running_without_rules()
    {
        var (result, runtime) = await Run("[[rule]]\nid = \"x\"\ntext = \"unterminated\n", ["src/a.cs"]);

        Assert.Equal(ResultStatus.Failed, result.Status);
        Assert.Empty(runtime.Prompts);
    }
}
