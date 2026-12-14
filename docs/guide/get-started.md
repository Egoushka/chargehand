---
title: "Get started in 10 minutes"
description: "Install chargehand as a dotnet tool, check the setup with doctor, write a profile, ask one question about your own repository, and send a bug report that has everything needed to debug it."
order: 1
section: "Get started"
---

You install one command, point it at a repository of yours, and ask a question that comes back as claims that each cite a file at a pinned commit. Nothing else has to run: no server, no gateway, no tracing service, no secret store. The commands on this page are run in a clean container on every change, up to the point where a model is called (see [what CI checks](#what-ci-checks)).
<!-- cites: src/Chargehand.Cli/Program.cs -->

## What you need

| you need | why | check |
|---|---|---|
| The .NET 10 SDK | `dotnet tool install` fetches chargehand from nuget.org | `dotnet --version` prints 10 or later |
| git | chargehand clones your repository at the commit you pin | `git --version` |
| One agent CLI, at the version chargehand pins | the worker that reads your code | `claude --version` prints 2.1.283, or `opencode --version` prints 2.0.18 |
| A way for that CLI to sign in | a Claude subscription or API key for Claude Code; a provider key for OpenCode | the CLI's own login, or `ANTHROPIC_API_KEY` |

A runtime at another version fails with `runtime_version_mismatch`, and with both CLIs installed you name one with `CHARGEHAND_RUNTIME`. [Troubleshooting](troubleshooting.md) has both. A ChatGPT or Codex subscription is not a runtime yet: chargehand has no adapter for it in this release.
<!-- cites: src/Chargehand/Onboarding/Doctor.cs -->

## 1. Install

```bash
npm install -g @anthropic-ai/claude-code@2.1.283
claude          # once: sign in, then exit
```

Claude Code needs Node 22 or later. Skip this step if you use OpenCode ([the quickstart](quickstart.md#opencode) shows how). Then install chargehand itself, a dotnet tool whose command is `chargehand`:
<!-- cites: src/Chargehand.Cli/Chargehand.Cli.csproj -->

<!-- check -->
```bash
dotnet tool install --global Chargehand
export PATH="$PATH:$HOME/.dotnet/tools"
chargehand --version
```

The package changes before 1.0, so `dotnet tool update --global Chargehand` is how you upgrade, and the version in your bug report is the one `chargehand --version` prints.
<!-- cites: src/Chargehand.Cli/Chargehand.Cli.csproj -->

## 2. Check the setup

<!-- check: exit=1 contains="no agent CLI found" -->
```bash
export CHARGEHAND_PROFILE="$HOME/.config/chargehand/profile.json"
mkdir -p "$(dirname "$CHARGEHAND_PROFILE")"
chargehand doctor
```

`doctor` prints a short report (Tool, Platform, Configuration, Checks) with one `ok`, `warn` or `fail` line per check, each with the fix, and exits 1 when a check fails. It shows whether a credential is set, never its value. With no profile yet it warns that defaults apply: that is fine. A `fail` on `runtime` means no agent CLI is on `PATH`; install one (step 1) and run it again. Without `CHARGEHAND_PROFILE`, chargehand reads `profiles/local.json` in the directory you run it from, which is not where you want a profile for your own repository.
<!-- cites: src/Chargehand/Onboarding/DoctorCli.cs -->

## 3. Write a profile for your repository

Run this from the repository you want to ask about:
<!-- cites: src/Chargehand.Cli/Program.cs -->

<!-- check -->
```bash
chargehand init . --profile "$CHARGEHAND_PROFILE"
```

`init` reads the repository's marker files, prints the ecosystems it found and the test command it proposes, and writes a starter profile that holds no secrets. It never overwrites a profile without `--force`. A profile is optional: with none, chargehand uses its defaults and your CLI's own default model.
<!-- cites: src/Chargehand/Onboarding/InitCli.cs -->

## 4. Ask a question

<!-- check: exit=1 contains="runtime_unavailable" -->
```bash
commit=$(git rev-parse HEAD)
cat > request.json <<EOF
{
  "contract_version": "request/v1",
  "text": "What does this repository do, and where does it start? Cite the files.",
  "context": {
    "interactive": false,
    "preset": "default",
    "repository": { "path": "$PWD", "commit": "$commit" }
  }
}
EOF
chargehand run < request.json
```

`run` prints `result/v1` on stdout and exits 0 when the run completed, 1 when it failed or was denied, 2 on an invalid request and 3 when it needs input. Chargehand works on the commit you pin, so uncommitted changes are not seen: commit first. Read the answer in `claims`; each one lists its file and lines. If the run failed, `error.action` says what to do.
<!-- cites: src/Chargehand.Cli/Program.cs -->

To ask from Claude Code or another editor instead, add chargehand as an MCP server: [Connect your editor or agent](clients.md).
<!-- cites: src/Chargehand.Cli/Program.cs -->

## 5. Tell us what happened

Whether it worked or not, one command writes what we need to debug a problem and nothing private:
<!-- cites: src/Chargehand.Cli/Program.cs -->

<!-- check -->
```bash
chargehand report
```

`report` writes `chargehand-report-<time>.md` in the current directory: versions, the doctor's checks, your profile, and the shape of your last run (nodes, models, tokens, how it ended). Keys, home paths, host names, addresses, e-mail addresses and the text of your request never enter it. [What is in it, and what is left out](troubleshooting.md#the-report-bundle).
<!-- cites: src/Chargehand/Onboarding/SupportBundle.cs -->

## How to give feedback

| you have | do this |
|---|---|
| An error | [Troubleshooting](troubleshooting.md), then a [setup problem or bug issue](https://github.com/Egoushka/chargehand/issues/new/choose) with the report pasted in |
| A question | [Discussions, Q&A](https://github.com/Egoushka/chargehand/discussions/new?category=q-a) |
| An idea, or something that got in your way | [An idea issue](https://github.com/Egoushka/chargehand/issues/new?template=idea.yml): say what you were trying to do, not only what to add |
| A result you liked, or did not | [Discussions, Show and tell](https://github.com/Egoushka/chargehand/discussions/new?category=show-and-tell) |

Feedback from a first run is the most useful kind: what you expected to find, where you stopped, which line of this page was wrong. Open an issue for a wrong line; it is a bug like any other.
<!-- cites: src/Chargehand.Cli/Program.cs -->

## What CI checks

`scripts/quickstart-check.sh` takes every command block above that follows a `check` marker and runs it, in order, in a fresh `mcr.microsoft.com/dotnet/sdk` container with no profile, no secrets and no agent CLI, against the package built from the commit. It fails when a command exits with another code than its marker says, when the output lacks the text the marker names, or when the report holds a planted key or home path. A model is never called, so the answer in step 4 is not checked here, and `doctor` is expected to fail on `runtime` in that container.
<!-- cites: scripts/quickstart-check.sh -->

## Next

- [Quickstart](quickstart.md): the same from a checkout, with OpenCode, the request's fields and how to read the result.
<!-- cites: src/Chargehand.Cli/Program.cs -->
- [Install with Docker Compose](install.md): a server, then [driven sessions](driven.md) that write pull requests.
<!-- cites: src/Chargehand.Cli/Program.cs -->
- [Start from a GitHub issue](github-start.md): label an issue, get a draft pull request.
<!-- cites: src/Chargehand.Cli/Program.cs -->
- [Troubleshooting](troubleshooting.md).
