<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/readme/banner-dark.svg">
  <img alt="chargehand: Ask a question about your code from your coding agent and get back claims that each cite a file and lines at a pinned commit, checked before you see them." src=".github/readme/banner-light.svg" width="100%">
</picture>

<p>
  <a href="https://github.com/Egoushka/chargehand/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/Egoushka/chargehand/actions/workflows/ci.yml/badge.svg"></a>
  <a href="https://www.nuget.org/packages/Chargehand"><img alt="NuGet version" src="https://img.shields.io/nuget/v/Chargehand?label=nuget&color=9a5b00"></a>
  <a href="LICENSE"><img alt="Licence: FSL-1.1-ALv2" src="https://img.shields.io/badge/licence-FSL--1.1--ALv2-5f5a51"></a>
</p>

Ask a question about your code from your coding agent and get back claims that each cite a file and lines at a pinned commit, checked before you see them.

<!-- readme:status:start -->
**Active**. I work on it this month.
<!-- readme:status:end -->

Coding agents answer in prose, and you cannot tell which sentence came from the code and which one the model made up.
chargehand runs the agent for you on a clone at a fixed commit, makes it cite a file and line range for every claim,
checks each citation exists before the claim leaves, and moves what it could not back up into open questions.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/readme/demo-dark.svg">
  <img alt="Terminal recording: chargehand run, then verify: one real run from docs/demo.md" src=".github/readme/demo-light.svg">
</picture>

<sub>One real run, quoted from <a href="docs/demo.md">docs/demo.md</a>: 8 claims kept, 4 moved to open questions, the result signed and checked offline.</sub>

## Quickstart

You need nothing but the .NET 10 SDK: `dnx` runs chargehand straight from NuGet, no clone, no install step. This asks
chargehand which run wrote a line of a repository; it works offline and needs no account.

```sh
curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0
export PATH="$HOME/.dotnet:$PATH"
git clone --depth 20 https://github.com/Egoushka/chargehand && cd chargehand
dnx Chargehand --yes -- why README.md:1
```

### Ask your first question

Questions run an agent, so this part needs [Claude Code](https://docs.anthropic.com/claude-code) 2.1.283 or later
(Node 22+) signed in with a subscription, or an `ANTHROPIC_API_KEY`. Add chargehand as an MCP server, pinned to the
[newest version on NuGet](https://www.nuget.org/packages/Chargehand) (it changes before 1.0):

```text
claude mcp add chargehand -e CHARGEHAND_RUNTIME=claude_code -- dnx Chargehand@0.19.41 --yes -- mcp
```

Then, in a Claude Code session inside the repository you want to ask about, say: *use chargehand to find where
retries are decided, and cite the code.* Cursor, VS Code, Codex, Gemini CLI and other MCP clients are in
[Connect your editor or agent](docs/guide/clients.md); running from a clone, or with OpenCode instead of Claude Code, is
in the [quickstart guide](docs/guide/quickstart.md).

## What it does

- **Answers with checked citations.** A read-only agent session (Claude Code or OpenCode) on a clone at a pinned
  commit returns typed JSON (`result/v1`): claims, open questions, a confidence, the cost and the prompts behind it.
  A citation (file and lines, commit, diff range, session message or input id) must exist at that commit before its
  claim leaves the worker; the worker gets one repair turn, then failing claims move to open questions.
- **Three ways in.** An MCP server (stdio or HTTP), an HTTP API and a CLI. Presets (`default`, `cheap`, `thorough`,
  `strict`, `draft`, `review`) set tools, token and dollar budgets, and whether a question may split into read-only
  subtasks.
- **Signed results.** With a signing key, a result is signed and `chargehand verify` checks it offline.
- **Writes, when you ask.** A `code` preset and driven batches write a tested branch or a draft pull request in a
  sandbox ([Writing a branch](docs/guide/writing.md); [Driven sessions](docs/guide/driven.md), on Claude Code or on
  Codex with a ChatGPT sign-in), and
  `/chargehand:change` takes one prompt to a reviewed local branch in Claude Code ([the change command](docs/guide/change.md)).
- **Shows its work.** A browser console ([Web UI](docs/guide/web-ui.md)), a run log with tokens, cache hits, cost and
  the prompt chain of every call, and Prompt CI, which gates prompt changes on paired evals ([Prompt CI](docs/guide/prompt-ci.md)).

## What it does not do

- It has no agent loop of its own and never calls a model provider: the workers are ordinary Claude Code or OpenCode
  sessions on your own sign-in. Driven sessions can also run Codex on a ChatGPT or Codex sign-in; answer sessions
  cannot.
- It is not a model gateway, a memory store (it uses yours over MCP) or a hosted service: you run it.
- A citation that resolves points at something that exists. Whether the cited text fully supports the claim is a
  separate support check, and the demo above shows it marking 2 claims as only partly supported.
- Splitting a question across parallel agents did not pay on the questions measured, so the shipped presets do not
  split ([ADR 0017](docs/adr/0017-split-runs-forked-siblings-and-merge.md)).

## How it works

1. **Intake** reads the request (`request/v1`) and picks one action: `answer`, `split`, `ask`, `deny` or `improve`.
   The last three stop the run with questions, a reason or a better request.
2. **Workers** are agent sessions on a clone of the repository at the pinned commit, inside the directories the
   profile allows.
3. **The evidence resolver** checks every citation against git, the session and the request. No claim reaches the
   result unless its citations resolved.
4. **The result** (`result/v1`) carries the claims, the open questions, usage and the prompt chain; the same record
   goes to the run log, which `show`, `cache` and `routes` read.

[ARCHITECTURE.md](ARCHITECTURE.md) maps the code.

| Measured | Value | Source |
|---|---|---|
| Citations that resolved, read-only runs | 50 of 50 (phase 3), 99 of 99 (phase 4) | [benchmarks](docs/benchmarks.md) |
| Cost of a split against one plain session | 1.53× ($0.00754 vs $0.00492 a run) for a blind score of 0.967 vs 0.950 | [phase 4](docs/benchmarks.md) |
| Deliberate prompt regressions Prompt CI blocked | 1 of 2, and only after the score added completeness | [Prompt CI](docs/benchmarks.md) |

## Docs

- [Overview](docs/guide/index.md) · [What it does, and how we know](docs/guide/capabilities.md) · [Reference](docs/guide/reference.md)
- [Quickstart guide](docs/guide/quickstart.md) · [Install with Docker Compose](docs/guide/install.md) · [Use it from an MCP client](docs/guide/mcp.md) · [Run the HTTP server](docs/guide/server.md)
- [Memory and services](docs/guide/memory-and-services.md) · [Benchmark](docs/guide/benchmark.md) · [Several runners](docs/guide/runners.md)
- [Get started in 10 minutes](docs/guide/get-started.md) · [Troubleshooting](docs/guide/troubleshooting.md) · [Getting help](SUPPORT.md)
- [Architecture](ARCHITECTURE.md) · [Decisions](docs/guide/decisions.md) · [Changelog](CHANGELOG.md) · [Roadmap](ROADMAP.md)

## Help and feedback

- **Something broke or surprised you:** [open an issue](https://github.com/Egoushka/chargehand/issues/new/choose). The
  bug form asks for the version, your agent and the run id; `dnx Chargehand@<version> --yes -- show <run-id>` prints
  the run record to paste (scrub hostnames, keys and session ids).
- **A question, or you tried it and have thoughts:** [Discussions](https://github.com/Egoushka/chargehand/discussions).
  Hearing "I got stuck at step 2" is worth as much as a bug report.
- **A security problem:** follow [SECURITY.md](SECURITY.md), not a public issue.
- **Contributing:** [CONTRIBUTING.md](CONTRIBUTING.md).

## Licence

Versions after v0.19.19 are under the [Functional Source License, Version 1.1, ALv2 Future License](LICENSE)
(FSL-1.1-ALv2): use, copy, modify and redistribute for any purpose other than a competing use; each version becomes
Apache-2.0 two years after its release. Releases up to and including v0.19.19 remain Apache-2.0
([LICENSE-APACHE-2.0](LICENSE-APACHE-2.0)). See [NOTICE](NOTICE).

<!-- readme:footer:start -->
---

<sub>Made by [Yehor Hrabovskyi](https://hrabovskyi.online) · [Functional Source License, Version 1.1, ALv2 Future licence](LICENSE).</sub>
<!-- readme:footer:end -->
