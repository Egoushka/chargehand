<!-- readme:header:start -->
<picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Egoushka/Egoushka/main/assets/card-chargehand-dark.svg"><img alt="chargehand" src="https://raw.githubusercontent.com/Egoushka/Egoushka/main/assets/card-chargehand-light.svg" width="100%"></picture>

<p>
  <img alt="status: Active" src="https://img.shields.io/badge/status-Active-2ea44f">
  <a href="https://github.com/Egoushka/chargehand/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/Egoushka/chargehand/actions/workflows/ci.yml/badge.svg"></a>
  <img alt="last commit" src="https://img.shields.io/github/last-commit/Egoushka/chargehand?label=last%20change">
</p>
<!-- readme:header:end -->

# chargehand

> Ask a question about your code from Claude Code or any MCP client and get back claims that each cite a file at a pinned commit, checked before you see them.

<!-- readme:status:start -->
**Active**. I work on it this month.
<!-- readme:status:end -->

```mermaid
flowchart LR
  caller[You or a program<br/>CLI · HTTP · MCP] -- request --> intake[Intake<br/>picks an action]
  intake -- answer or split --> workers[Agent sessions<br/>Claude Code or OpenCode]
  intake -- ask · deny · improve --> result
  workers -- claims + citations --> resolver[Evidence resolver<br/>checks each citation]
  resolver --> result[Typed result<br/>claims · open questions · cost]
  workers -. code preset, driven batches .-> branch[Tested branch<br/>or draft pull request]
  resolver --> log[(Run log<br/>tokens · cache · prompts)]
```

## Why

Coding agents answer in prose. A program that calls one needs something it can check: claims tied to files at a
commit, diffs, session messages or the caller's own inputs, plus a confidence and the exact prompts behind the answer.
I also wanted the control flow (the task graph, budgets, retries, parallelism) in code rather than in a prompt, so each
agent's context stays small, cached and disposable.

## What it does

**Answers with checked citations.** You ask a question about a repository; chargehand runs a read-only agent session
(Claude Code or OpenCode) on a clone at a pinned commit and returns typed JSON (`result/v1`): claims, open questions, a
confidence, the cost and the prompts behind it. A *citation* is a file and line range, a commit, a diff range, a
session message or an input id. Each one must exist at the pinned commit before a claim leaves its worker; the worker
gets one repair turn, and claims that still fail move to open questions.

You reach it as an MCP server (stdio or HTTP), an HTTP API or a CLI. Presets (`default`, `cheap`, `thorough`,
`strict`, `draft`, `review`) set the tools, the token and dollar budgets and whether a question may be split into 2 to 4
read-only subtasks.

Also in the box, each with its own guide:

- A `code` preset and **driven batches** that write a tested branch or a draft pull request in a sandbox
  ([Writing a branch](docs/guide/writing.md), [Driven sessions](docs/guide/driven.md)).
- `/chargehand:change`, a Claude Code plugin command: one prompt to a reviewed change on a local branch
  ([the change command](docs/guide/change.md)).
- An operator console in the browser ([Web UI](docs/guide/web-ui.md)).
- *Prompt CI*, which gates prompt and preset changes on paired evals; the run log records tokens, cache hits, cost and
  the prompt chain of every call ([Prompt CI](docs/guide/prompt-ci.md)).

Not here: an agent loop of its own, direct calls to model providers, a model gateway, a memory store (it uses yours
over MCP), a hosted service. A citation that resolves points at something that exists; checking that the cited text
supports the claim is planned, not built ([roadmap](ROADMAP.md)).

> [!WARNING]
> Before 1.0. The images have no `latest` tag: pin an exact version and read the [changelog](CHANGELOG.md) before you upgrade.

## Quick start

Ask Claude Code a question about your own repository, with no clone of chargehand.

> **New here?** [Get started in 10 minutes](docs/guide/get-started.md) installs a `chargehand` command, checks your setup and asks a first question.
> **Something broke?** Run `chargehand report` and [open an issue](https://github.com/Egoushka/chargehand/issues/new/choose) with what it writes: keys, home paths, host names and your request text are left out. [Troubleshooting](docs/guide/troubleshooting.md) lists the usual errors.

Install the .NET 10 SDK, which provides `dnx`:

```bash
curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0
export PATH="$HOME/.dotnet:$PATH"
```

Install Claude Code 2.1.283 — it needs Node 22 or later (Node 18 and 20 fail with `EBADENGINE`) — then sign in
(run `claude` once), or get a token for the workers with `claude setup-token` (an `ANTHROPIC_API_KEY` works too and
bills per token):

```bash
npm install -g @anthropic-ai/claude-code@2.1.283
```

Then add chargehand as an MCP server:

```bash
claude mcp add chargehand -e CLAUDE_CODE_OAUTH_TOKEN=<token> -- dnx Chargehand@0.19.4 --yes -- mcp
```

Replace `0.19.4` with the newest version of the [`Chargehand` package](https://www.nuget.org/packages/Chargehand) on
nuget.org and pin it: the package changes before 1.0. In a Claude Code session in the repository you want to ask
about, say: *use chargehand to find where retries are decided, and cite the code.* The answer lists claims, each
with its file and lines. Other editors and agents (Cursor, VS Code, Codex, Gemini CLI and more) are in
[Connect your editor or agent](docs/guide/clients.md). To ask one question about chargehand itself from a clone,
without MCP, see the [quickstart guide](docs/guide/quickstart.md), which also covers OpenCode instead of Claude Code
and what to do when a run fails.

## How it works

1. **Intake** reads the request (`request/v1`) and writes a *Task Spec*: one action, `answer`, `split`, `ask`, `deny`
   or `improve`. The last three stop the run with questions, a reason or a better request. A preset can also stop a
   run for approval above a risk or cost estimate.
2. **Workers** are ordinary Claude Code or OpenCode sessions on a clone of the repository at the pinned commit,
   inside the directories the profile allows. chargehand never calls a model provider itself.
3. **The evidence resolver** checks every citation against git, the session and the request. The invariant: no claim
   reaches the result unless its citations resolved.
4. **The result** (`result/v1`) carries the claims, the open questions, usage and the prompt chain. The same record
   goes to the run log, which `show`, `cache` and `routes` read.

Writing runs follow the same path with a sandboxed worker: the `code` preset verifies a branch with the repository's
tests, and driven batches add an egress allowlist, a runner that alone holds the Docker socket, and a check gate
before a pull request opens. [ARCHITECTURE.md](ARCHITECTURE.md) maps the code.

## Numbers

| | Value | Source |
|---|---|---|
| Citations that resolved, read-only runs | 50 of 50 (phase 3), 99 of 99 (phase 4) | [benchmarks](docs/benchmarks.md) |
| Cost of a split against one plain session | 1.53× ($0.00754 vs $0.00492 a run) for a blind score of 0.967 vs 0.950 | [phase 4](docs/benchmarks.md) |
| Deliberate prompt regressions Prompt CI blocked | 1 of 2, and only after the score added completeness | [Prompt CI](docs/benchmarks.md) |
| Quality benchmark on public repositories | 13 tasks over 4 pinned repositories; no real run yet | [benchmark](docs/guide/benchmark.md) |

## Lessons

- **Parallelism did not pay on the questions I measured.** Splits resolved every citation but cost half again as
  much for a small score gain, so the shipped `default`, `review` and `draft` presets allow no split
  ([ADR 0017](docs/adr/0017-split-runs-forked-siblings-and-merge.md)).
- **A score that measures what run-time checks already enforce catches nothing.** The first Prompt CI score measured
  grounding, which the resolver already forces, so a prompt that dropped a third of the claims passed. The score now
  multiplies grounding by completeness ([ADR 0019](docs/adr/0019-prompt-ci-and-routing-report.md)).

## Docs

- [Overview](docs/guide/index.md): what it is, how a run works, what it leaves out, status
- [What it does, and how we know](docs/guide/capabilities.md): each capability with its status and evidence
- [Get started in 10 minutes](docs/guide/get-started.md) · [Troubleshooting](docs/guide/troubleshooting.md) · [Getting help](SUPPORT.md)
- [Quickstart](docs/guide/quickstart.md) · [Install with Docker Compose](docs/guide/install.md): from a clone, or from the release images
- [Use it from an MCP client](docs/guide/mcp.md) · [Run the HTTP server](docs/guide/server.md) · [Web UI](docs/guide/web-ui.md)
- [Writing a branch](docs/guide/writing.md) · [Driven writing sessions](docs/guide/driven.md) · [Several runners](docs/guide/runners.md)
- [The change command](docs/guide/change.md): the Claude Code plugin
- [Memory and services](docs/guide/memory-and-services.md) · [Prompt CI](docs/guide/prompt-ci.md) · [Benchmark](docs/guide/benchmark.md)
- [Reference](docs/guide/reference.md): commands, routes, presets, contracts, profile fields, environment variables
- [A recorded demo](docs/demo.md): one question, a plain answer and a checked answer
- [Architecture](ARCHITECTURE.md) · [Decisions](docs/guide/decisions.md) · [Changelog](CHANGELOG.md) · [Roadmap](ROADMAP.md)
- [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [License (FSL-1.1-ALv2)](LICENSE)

## License

Versions after v0.19.19 are under the [Functional Source License, Version 1.1, ALv2 Future License](LICENSE)
(FSL-1.1-ALv2): you may use, copy, modify and redistribute the code for any purpose other than a competing use, and each
version converts to Apache-2.0 two years after its release.

Releases up to and including v0.19.19 were published under Apache-2.0 and remain Apache-2.0
([LICENSE-APACHE-2.0](LICENSE-APACHE-2.0)). See [NOTICE](NOTICE).
