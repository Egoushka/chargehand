<picture>
  <source media="(max-width: 600px)" srcset=".github/readme/welcome-phone.svg">
  <img alt="chargehand: a till receipt for an answer about code. Each claim names a file and line; four claims that could not be proven moved to open questions." src=".github/readme/welcome.svg" width="100%">
</picture>

<p>
  <a href="https://github.com/Egoushka/chargehand/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/Egoushka/chargehand/actions/workflows/ci.yml/badge.svg"></a>
  <a href="https://www.nuget.org/packages/Chargehand"><img alt="NuGet version" src="https://img.shields.io/nuget/v/Chargehand?label=nuget&color=9a5b00"></a>
  <a href="LICENSE"><img alt="Licence: FSL-1.1-ALv2" src="https://img.shields.io/badge/licence-FSL--1.1--ALv2-5f5a51"></a>
</p>

Ask your coding agent a question about code and get an answer with a receipt: every claim names a file and its lines, looked up before you read it.

Coding agents answer in prose, and you cannot tell which sentence came from the code and which one the model made up.
chargehand runs the agent for you on a clone at a fixed commit, makes it cite a file and line range for every claim,
checks each citation exists before the claim leaves, and moves what it could not back up into open questions.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/readme/demo-dark.svg">
  <img alt="Terminal recording: chargehand run, then verify: one real run from docs/demo.md" src=".github/readme/demo-light.svg">
</picture>

<sub>One real run, quoted from <a href="docs/demo.md">docs/demo.md</a>: 8 claims kept, 4 moved to open questions, the result signed and checked offline.</sub>

## Where a checked citation changes things

- **Ask from the agent you already work in, and see which sentences to lean on.** Add chargehand to Claude Code as a
  plugin, or to another MCP client (MCP is the protocol agents use to call outside tools). Each claim comes with its
  file and lines, a confidence and a verdict on whether the cited text backs it: `supported`, `partial` or `unchecked`.
  A claim the text does not back moves to `open_questions`, next to what the worker says it did not read
  ([support checking](docs/guide/support-and-signing.md), [client setup](docs/guide/clients.md)).
- **Send someone an answer they can check without trusting you.** With a signing key the result is signed, and
  `chargehand verify` checks it offline with your public key. They need no account and no model; the quickstart does
  it with a sample.
- **Write release notes where each line names its commit.** `chargehand release-notes . --from <tag> | chargehand run`
  works on any git repository. It also lists the commits it left out and why.
  `chargehand incident .` builds the same kind of request from an alert on stdin, to ask what caused it.
- **Have pull requests reviewed with findings that cite lines.** A [reusable GitHub Actions
  workflow](docs/guide/review-workflow.md) sends the diff to a chargehand server you run and keeps one comment up to
  date.
- **Go from one prompt to a reviewed local branch.** In Claude Code, `/chargehand:change` researches, writes, runs the
  tests and has chargehand review the result ([the change command](docs/guide/change.md)). With a server and Docker,
  [driven sessions](docs/guide/driven.md) work in containers and open draft pull requests.
- **Use an answer as data in your own program.** `POST /v1/runs` returns JSON that follows a published
  [schema](schemas/result/v1/result.schema.json), with .NET types in the `Chargehand.Contracts` package
  ([HTTP server](docs/guide/server.md), [a sample caller](samples/ContentEngineCall)).

## One question, checked

This repository was asked about its own code, at commit `9092c1b1`, with the `cheap` preset on Claude Code. `chargehand`
is the installed tool (`dotnet tool install --global Chargehand`), and `CHARGEHAND_SIGNING_KEY_FILE` names an ECDSA
P-256 private key ([signing](docs/guide/support-and-signing.md)):

```bash
cat > request.json <<JSON
{
  "contract_version": "request/v1",
  "text": "Where is the per-run dollar budget enforced, and what happens to a run that passes it? Cite path:line for each statement.",
  "context": { "interactive": false, "preset": "cheap",
               "repository": { "path": "$PWD", "commit": "$(git rev-parse HEAD)" } }
}
JSON
chargehand run < request.json > result.json
```

It returned 14 claims, 8 `supported` and 6 `partial`, and 9 open questions. Four of the claims, with the fields laid out
as lines:

```text
supported  0.95  src/Chargehand/Nodes/WorkerNode.cs:207-216
  Enforcement point: WorkerNode.Watch polls the session's messages and compares their priced total
  (Usage(...).Usd) against r.CapUsd. If the total exceeds the cap, or the input tokens exceed MaxInputTokens,
  it calls runtime.InterruptAsync on the session.

supported  0.95  src/Chargehand/Nodes/WorkerNode.cs:299-300, :312-318
  For a cap interrupt, Failure routes to Stopped. Stopped builds a CostCapReached error with the message
  'worker stopped at its USD cap: $X spent of $Y'.

partial    0.45  src/Chargehand/Config/Preset.cs:57-58
  Each preset carries a NodeBudget with MaxUsd and MaxInputTokens; the node is interrupted above MaxInputTokens.

partial    0.40  src/Chargehand/Orchestrator.cs:187-192
  Before a run starts, an agent that reports no token usage is refused with ErrorCode.RuntimeUncapped,
  because the dollar cap cannot hold on it.
```

Among the open questions, in the run's own words:

```text
Because the watcher polls, the overshoot past CapUsd between polls is not bounded; the poll interval (_poll)
value was not checked.

Partly supported by its citation: Each preset carries a NodeBudget with MaxUsd and MaxInputTokens; the node is
interrupted above MaxInputTokens. (NodeBudget has MaxInputTokens and MaxUsd, and the node is interrupted above
MaxInputTokens, but the cited text does not show that each preset carries one.)
```

The first is a limit of the budget you would want to know before relying on it. The second is a claim that reads fine
and whose citation shows only part of it. The whole signed result is in
[docs/examples/result.json](docs/examples/result.json).

## Quickstart

With git and the .NET 10 SDK or later, check that sample answer. No account or model is needed: `dnx` runs chargehand
from NuGet with no install step.

```sh
git clone --depth 20 https://github.com/Egoushka/chargehand
cat > sample-key.pub <<'EOF'
-----BEGIN PUBLIC KEY-----
MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEL0NTjlfKwT1RNpL4LGdeSmDSE9RF
X0BQGKcN8WSscy2SP8wVnNw2DEurzx1uiItBMaqCMmNDGuY0ZgwqLy+W9w==
-----END PUBLIC KEY-----
EOF
dnx Chargehand@0.29.2 --yes -- verify chargehand/docs/examples/result.json --public-key sample-key.pub
```

It prints `valid: signed with key 81d8f63170ba7068`. Now change one number in the answer and check again:

```sh
sed 's/1.00 USD/2.00 USD/' chargehand/docs/examples/result.json > changed.json
dnx Chargehand@0.29.2 --yes -- verify changed.json --public-key sample-key.pub || echo "exit $?"
```

```text
INVALID: the signature does not match the result: it was changed after signing, or signed by another key
exit 1
```

## Ask your first question

This part calls a model, so it needs Claude Code 2.1.283 or later, signed in. Install the plugin:

```bash
claude plugin marketplace add Egoushka/chargehand
claude plugin install chargehand@chargehand
```

Then, in a Claude Code session inside your repository, say: *use chargehand to find where retries are decided, and cite
the code.* For Cursor, VS Code, Codex, Gemini CLI and other clients see
[Connect your editor or agent](docs/guide/clients.md). For the command line, or OpenCode in place of Claude Code, see
[Get started](docs/guide/get-started.md).

## What it does

- **Checks every citation before the claim leaves.** A read-only agent session (Claude Code or OpenCode) works on a
  clone at a pinned commit. A file and lines, commit, diff range, session message or input id that it cites must exist
  there. The worker gets one repair turn, then failing claims move to open questions.
- **Judges support.** One more call to a small model reads each claim beside the text it cites.
- **Caps spend.** Presets (`default`, `cheap`, `thorough`, `strict`, `draft`, `review` and others) set tools, token and
  dollar budgets, and whether a question may split into read-only subtasks.
- **Takes requests three ways.** An MCP server (stdio or HTTP), an HTTP API and a CLI.
- **Writes, when you ask.** A `code` preset and driven batches write a tested branch or a draft pull request in a
  sandbox ([Writing a branch](docs/guide/writing.md)).
- **Shows its work.** A browser console ([Web UI](docs/guide/web-ui.md)), a run log with tokens, cache hits, cost and
  the prompt chain of every call, and Prompt CI, which gates prompt changes on paired evals
  ([Prompt CI](docs/guide/prompt-ci.md)).

## What it does not do

- The support verdict is a model's opinion, not a proof. On 30 labelled claims it agreed with the labels 25 times; every
  miss was a partly supported claim it judged unsupported. It does not check claims that cite only a URL, a commit or a
  session message ([how accurate it is](docs/guide/support-and-signing.md#how-accurate-it-is)).
- Citations that resolve are not what sets it apart: in the [phase 4 comparison](docs/benchmarks.md) a plain session's
  citations all resolved too. What it adds is the check before you see a claim, the support verdict and the signature.
- A signature shows that the result did not change after signing. It does not show that the answer is right.
- It has no agent loop of its own and never calls a model provider: the workers are ordinary Claude Code, OpenCode or
  Codex sessions on your own sign-in.
- It is not a model gateway, a memory store (it uses yours over MCP) or a hosted service: you run it.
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

## Where it is going

From the [roadmap](ROADMAP.md).

| What | State |
|---|---|
| Checked and support-judged citations, signed results | Works today |
| Conversations you can follow and steer from the console, and more agents as read-only workers over ACP (agent client protocol) ([spec](docs/specs/2026-10-28-cycle-a-conversations-and-acp-design.md)) | In progress |
| Label a GitHub issue, get a draft pull request: built and tested against a fake GitHub, not yet run against the real one ([guide](docs/guide/github-start.md)) | In progress |
| chargehand as an agent inside editors, with citations you can click, and a view of a result inside MCP clients | Planned |
| An agent-to-agent (A2A) server so Jira, Gemini Enterprise and Teams can send it work | Planned |
| A published benchmark on public repositories: the harness is built, no result yet ([benchmarks](docs/benchmarks.md)) | Planned |
| A client of your own over the same engine ([spec](docs/specs/2026-10-02-a-client-of-your-own-design.md)) | Planned |

## Docs

- [Overview](docs/guide/index.md) · [What it does, and how we know](docs/guide/capabilities.md) · [Reference](docs/guide/reference.md)
- [Quickstart guide](docs/guide/quickstart.md) · [Install with Docker Compose](docs/guide/install.md) · [Use it from an MCP client](docs/guide/mcp.md) · [Run the HTTP server](docs/guide/server.md)
- [Memory and services](docs/guide/memory-and-services.md) · [Benchmark](docs/guide/benchmark.md) · [Several runners](docs/guide/runners.md)
- [Get started in 10 minutes](docs/guide/get-started.md) · [Troubleshooting](docs/guide/troubleshooting.md) · [Getting help](SUPPORT.md)
- [Architecture](ARCHITECTURE.md) · [Decisions](docs/guide/decisions.md) · [Changelog](CHANGELOG.md) · [Roadmap](ROADMAP.md)

## Help and feedback

- **Something broke or surprised you:** [open an issue](https://github.com/Egoushka/chargehand/issues/new/choose). Run
  `chargehand doctor` to check your setup, then `chargehand report` (or `chargehand report --stdout`) and paste the
  bundle the bug form asks for; keys, home paths, hosts and request text are taken out. Read it before posting, and
  scrub anything else private.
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
