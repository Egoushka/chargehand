---
title: "Troubleshooting"
description: "Fixes for the failures a new chargehand user hits: missing runtime, sign-in, a ChatGPT or Codex subscription, repository access, the server and Docker."
order: 12
section: "Guides"
---

Each heading below is what you see; under it are the cause and the fix. The strings come from chargehand's source and were checked against it. A failed run returns a `result/v1` whose `error` carries a `code`, a `message` and an `action`; [the reference](reference.md#error-codes) lists every code. Run `doctor` first when you can: it prints one `ok`, `warn` or `fail` line per check, each with its fix, and exits 1 when one fails. <!-- cites: src/Chargehand/Onboarding/Doctor.cs -->

```bash
dotnet run --project src/Chargehand.Cli -- doctor
```

In a Docker install the command is `docker compose exec chargehand dotnet /app/bin/Chargehand.Cli.dll doctor` ([install](install.md#6-check-it-with-doctor)). <!-- cites: Dockerfile -->

## Which runtime, and what a subscription can do

### I have a ChatGPT or Codex subscription and no API key

A ChatGPT or Codex subscription runs chargehand's driven sessions (issue to branch to pull request), not its research workers. Set `driven.agent` to `codex` and `codex.home` to the directory a `codex login` wrote its `auth.json` in ([Running sessions with Codex](driven.md#running-sessions-with-codex)). No Anthropic credential is needed for that. <!-- cites: src/Modules/Chargehand.Modules.Sessions/Api/CodexSettings.cs -->

What a login does not do, and what stays as before: <!-- cites: src/Modules/Chargehand.Modules.Sessions/Api/CodexSettings.cs -->
- The research workers are OpenCode, Claude Code and agents over the agent client protocol (ACP). The pinned Codex ACP agent still starts only with an API key: `doctor` fails with `acp:codex has no acp.agents.codex.api_key_secret: ACP agents run on an API key or a gateway's key, never a login`, and chargehand never picks Codex's `chat-gpt` sign-in ([ACP agents](acp.md)). <!-- cites: src/Chargehand/Onboarding/Doctor.cs -->
- A Codex session that reaches its plan's limit waits and resumes. It does not fall back to an API key, because that fallback is Claude-only. <!-- cites: tests/Chargehand.Modules.Sessions.Tests/CodexDriverTests.cs -->
- The login is readable by the session's code, and the dollar and percentage caps do not count it. `doctor` says so as a warning. <!-- cites: src/Chargehand/Onboarding/Doctor.cs -->

Options for a research worker today: <!-- cites: src/Runtimes/Chargehand.Runtimes.Acp/Api/AcpLaunchEnvironment.cs -->

- Give the Codex ACP agent an `OPENAI_API_KEY` through `acp.agents.codex.api_key_secret` ([setup](acp.md)). <!-- cites: src/Runtimes/Chargehand.Runtimes.Acp/Api/AcpLaunchEnvironment.cs -->
- Use a Claude Code subscription instead: run `claude` once and sign in, or set `CLAUDE_CODE_OAUTH_TOKEN` from `claude setup-token` ([quickstart](quickstart.md#claude-code)). <!-- cites: src/Runtimes/Chargehand.Runtimes.ClaudeCode/Api/ClaudeCodeSettings.cs -->
- Keep using the Codex CLI as the client: it can call chargehand over MCP ([Codex setup](clients.md#codex), run and connected). <!-- cites: tests/Chargehand.Tests/ClientsGuideTests.cs -->

ChatGPT itself cannot connect to chargehand's MCP server: it needs OAuth 2.1 sign-in and chargehand accepts only its own bearer keys ([ChatGPT](clients.md#chatgpt)). <!-- cites: src/Chargehand.Server/ChargehandServer.cs -->

Not verified: whether OpenCode can use a ChatGPT login through its own `opencode auth login`. chargehand does not manage that sign-in. <!-- cites: src/Chargehand/Onboarding/Doctor.cs -->

### `driven.agent is codex but the profile has no codex block`

The profile names Codex as the session agent without saying how it logs in. Add a `codex` block with `version` and exactly one of `home` or `api_key_secret`; the other messages (`codex.version is required`, `codex sets both home and api_key_secret: use one credential`, `codex needs a credential: home or api_key_secret`) name the missing or doubled key the same way. <!-- cites: src/Modules/Chargehand.Modules.Sessions/Api/CodexSettings.cs -->

### `codex is version A but the profile pins B; rebuild the session image with the pinned version`

The session refuses to start when the Codex binary in the image is not the version `codex.version` names. Build the session image with `CODEX_VERSION` set to that exact string, or change `codex.version`. <!-- cites: src/Modules/Chargehand.Modules.Sessions/Api/AgentVersion.cs -->

### `a Codex home may only be one the runner is configured for (--codex-homes)`

The runner mounts only the login directories it was started with. Start it with `--codex-homes` naming the same path as `codex.home`, written exactly the same. <!-- cites: src/Modules/Chargehand.Modules.Runners/Api/RunnerPolicy.cs -->

### `codex.home <dir> holds no auth.json on this machine`

`doctor` found no login in that directory. Run `codex login` with `CODEX_HOME` set to it, on the machine that runs the sessions. <!-- cites: src/Chargehand/Onboarding/Doctor.cs -->

### `no agent CLI found on PATH (claude, opencode)`

Error code `runtime_unavailable`. Neither worker CLI is installed, so chargehand has nothing to drive. Install Claude Code or OpenCode at the pinned version ([quickstart](quickstart.md#prerequisites)), or name one with the profile's `runtime` field or `CHARGEHAND_RUNTIME`. <!-- cites: src/Modules/Chargehand.Modules.Research/Api/RuntimeSelector.cs -->

### `more than one agent CLI found on PATH: ...`

Error code `runtime_ambiguous`. Both `claude` and `opencode` are installed and nothing says which to use. Set `CHARGEHAND_RUNTIME` to `opencode` or `claude_code`, or set `"runtime"` in the profile. <!-- cites: src/Modules/Chargehand.Modules.Research/Api/RuntimeSelector.cs -->

### `Claude Code CLI is X; this adapter is pinned to Y.` or `OpenCode server runs X; ...`

Error code `runtime_version_mismatch`. The installed runtime is not the version the adapter was built and tested against. Install the pinned version (OpenCode 2.0.18, Claude Code 2.1.283 in the quickstart table), or set the version you run in the profile's `claude_code.version` or `opencode.version`. For Claude Code, `>=2.1.283` accepts that version and newer ones of major 2; with no `claude_code` block the same range applies ([install](install.md#if-something-fails)). <!-- cites: src/Runtimes/Chargehand.Runtimes.ClaudeCode/Api/ClaudeCodeWorkerRuntime.cs -->

### `cannot start claude: ...` or `cannot start opencode: ...`

Error code `runtime_unavailable`. The binary is not on `PATH` for the process that runs chargehand. Install it, or set `claude_code.binary` in the profile; for OpenCode, either put `opencode` on `PATH` or add an `opencode` block with `url`, `password_secret` and `version`. If the message is `claude --version exited N: ...`, run `claude --version` by hand and fix what it reports. <!-- cites: src/Runtimes/Chargehand.Runtimes.ClaudeCode/Api/ClaudeCodeWorkerRuntime.cs -->

### `claude is not signed in and no Claude Code credential is set`

Error code `runtime_unavailable`. chargehand runs `claude auth status` before the first call and it exited non-zero. Run `claude` once and sign in, or set `CLAUDE_CODE_OAUTH_TOKEN` (from `claude setup-token`) or `ANTHROPIC_API_KEY`. In Docker there is no interactive login, so one of the two variables is required, and the server exits at start without one ([install](install.md#5-bring-it-up)). <!-- cites: src/Runtimes/Chargehand.Runtimes.ClaudeCode/Api/ClaudeCodeWorkerRuntime.cs -->

### `both ANTHROPIC_API_KEY and CLAUDE_CODE_OAUTH_TOKEN are set`

Error code `invalid_request`. Claude Code takes one credential. Unset one, or add a `claude_code` block to the profile naming one of `api_key_secret` and `oauth_token_secret`. An API key left in your shell also switches workers to per-token billing, so unset it if you meant to use a subscription. <!-- cites: src/Runtimes/Chargehand.Runtimes.ClaudeCode/Api/ClaudeCodeSettings.cs -->

### `opencode serve exited N before answering` or `opencode serve did not answer on ... within Ns`

Error code `runtime_unavailable`. With no `opencode` block, chargehand starts its own `opencode serve` on `127.0.0.1` and a free port. It exited or never answered. Run `opencode serve` by hand and fix what it reports (usually a provider variable such as `ANTHROPIC_API_KEY` is missing), or add an `opencode` block that points at a server you run. `doctor` warns `none of ANTHROPIC_API_KEY, OPENAI_API_KEY, ... is set` in the same case. <!-- cites: src/Runtimes/Chargehand.Runtimes.OpenCode/Api/OpenCodeServerProcess.cs -->
<!-- cites: src/Chargehand/Onboarding/Doctor.cs -->

### `the OpenCode server at ... is not reachable`

Error code `runtime_unavailable`. The profile has an `opencode` block with a `url`, and nothing answers there. Start the server (`scripts/opencode-serve.sh <opencode-binary> profiles/local.opencode.json 4296` from a checkout) or fix the `url`. chargehand starts nothing when it is given a URL. <!-- cites: src/Runtimes/Chargehand.Runtimes.OpenCode/Api/OpenCodeClient.cs -->

### `... did not start within N seconds` or `... could not start as an ACP agent`

Error code `runtime_unavailable`. The ACP agent, such as Codex, is started with `npx` on first use and the package download can be slow. Run the command named in the `action` by hand once to warm the cache, and check the key and the network. If the message is `... offers no authentication method '...'`, the `auth_method` in `acp-agents.json` is wrong for that agent. <!-- cites: src/Chargehand.Acp/AcpWorkerRuntime.cs -->
<!-- cites: src/Chargehand.Acp/AcpConnection.cs -->

## Setup and profile

### `dotnet` refuses to build, or says no compatible SDK is found

`global.json` pins .NET SDK 11.0.100 and rolls forward to later feature bands, so you need the .NET 11 SDK ([quickstart](quickstart.md#prerequisites)). The exact text of this message comes from `dotnet`, not from chargehand; it is not verified here. <!-- cites: global.json -->

### `doctor` says `fail profile`

The profile is not valid JSON, or a field is wrong. The line carries the file path and the reason, for example `no secret source resolved '...'` is a different failure (next entry). Fix the JSON; `profiles/profile.schema.json` describes every field, and [the reference](reference.md#profile-fields) lists them. With no file at all, `doctor` warns `no file at ...; defaults apply` and `init` writes a starter one. <!-- cites: src/Chargehand/Onboarding/Doctor.cs -->

### `no secret source resolved '<item>'`

The profile names a secret item (`http.api_key_secret`, an `opencode.password_secret`, `driven.push_secret` and so on) and none of the profile's secret sources has a value for it. By default the source is your environment: the item `chargehand-api-key` is read from `CHARGEHAND_API_KEY`, that is the upper-case name with `-` turned into `_`. `doctor` shows it as `missing (field)` with the variable to set. If a command source is configured and takes too long, the message ends `(a command source timed out after N s)`. <!-- cites: src/Shared/Chargehand.Kernel/SecretSources.cs -->
<!-- cites: src/Chargehand/Onboarding/Doctor.cs -->

### The profile is not found

Every command reads `profiles/local.json` unless `--profile <path>` or `CHARGEHAND_PROFILE` names another file. The flag goes before the command: `chargehand --profile <path> run`. A missing file is not an error: defaults apply, and the shipped presets then name placeholder models, so set `models` in a profile before a real run ([quickstart](quickstart.md#write-a-profile)). <!-- cites: src/Chargehand/Config/Profile.cs -->

## Requests and repositories

### `repository_not_allowed`: `repository ... is outside the profile's repository_roots`

The repository sits outside every directory in `repository_roots`. Clone it under one of them, or add a directory that contains it (`"/"` allows any). Without `repository_roots`, `run` and `mcp` allow `worker_root` and the directory they were launched in; `serve` allows `worker_root` only, so a server that answers for your own repositories needs `repository_roots` set (`doctor` warns about this). In Docker the path is the container's: `/srv/chargehand/repos/<repo>`. <!-- cites: src/Chargehand/Orchestrator.cs -->
<!-- cites: src/Chargehand/Onboarding/Doctor.cs -->

### `worker checkouts must live outside the home directory (ADR 0003)`

Error code `repository_not_allowed`. `worker_root` defaults to `/var/tmp/chargehand/work`; a value under your home directory is refused. Set `worker_root` to a directory outside it. <!-- cites: src/Chargehand/Orchestrator.cs -->
<!-- cites: src/Chargehand/Config/Profile.cs -->

### `checkout_invalid`: `... is not a git checkout on this server` or `commit ... is not in ...`

The `context.repository.path` is not a git working tree, or the pinned commit is not in it. Point it at a checkout (the message lists the names the server knows), and `git fetch` the commit first. A request pins a commit, so a commit you have not fetched is not found. If a clone under `worker_root/.checkouts` was left half-made, delete it and retry. <!-- cites: src/Chargehand/Orchestrator.cs -->

### `checkout_has_secrets`

A driven session refuses a clone that tracks files the preset denies reading, such as `*.env`. Pin a commit that does not track them, or remove them from the repository ([quickstart](quickstart.md#allow-the-repository)). <!-- cites: src/Chargehand/Orchestrator.cs -->

### The run ends `needs_input` and exits 3

The request named no repository, or intake needs an answer. This is not a failure: answer the question it asks, or add `context.repository`. Exit codes of `run`: 0 completed, 1 failed or denied, 2 a usage error such as an invalid request, 3 needs input ([quickstart](quickstart.md#run-it)). <!-- cites: src/Chargehand.Cli/Program.cs -->

### `rate_limited`, `provider_unavailable`, `cost_cap_reached`, `deadline_exceeded`

`rate_limited` (HTTP 429 from the provider) and `provider_unavailable` (502, 503, 504) are retryable: retry when the provider answers, or map the preset to a model with more headroom. `cost_cap_reached` means a node passed its USD cap or token budget: raise `context.budget_usd` or ask a narrower question. `deadline_exceeded` means a node's turn was interrupted: retry or narrow the question. Without a `prices` entry for the model, USD caps cannot fire, only token budgets ([quickstart](quickstart.md#write-a-profile)). <!-- cites: src/Chargehand.Server/Console/InboxCatalog.cs -->

### `sandbox_unavailable`: `no sandbox is available for this machine`

A writing preset ran where neither `sandbox-exec` (macOS) nor `bwrap` (Linux) is installed. Install bubblewrap, or set `sandbox.kind` to `none` in the profile if you accept running a repository's tests unconfined. <!-- cites: src/Modules/Chargehand.Modules.Research/Api/SandboxSelector.cs -->

## Server and MCP

### `401` on every route

Every route, `/v1/mcp` included, requires `Authorization: Bearer <key>`, also on loopback. A missing or wrong key gets 401. `doctor` reports `answers at ... but refuses the key` when the running server uses a different key than the item the profile names: restart the server or fix the item ([server](server.md#the-bearer-key)). <!-- cites: src/Chargehand.Server/ChargehandServer.cs -->
<!-- cites: src/Chargehand/Onboarding/Doctor.cs -->

### `http.listen X is not loopback; set http.allowed_hosts (ADR 0024)`

The server refuses to start when it binds beyond loopback without `http.allowed_hosts`. Name the host names clients use, and keep the bearer key. A request whose `Host` header is neither `localhost`, `127.0.0.1` nor in `allowed_hosts` is answered `400` ([server](server.md#binding-and-allowed-hosts)). <!-- cites: src/Chargehand.Server/ChargehandServer.cs -->

### `doctor` says `does not answer at http://127.0.0.1:4300`

Nothing is listening. Start it with `chargehand serve` and check `http.listen` and `http.port` (default `4300`). If another program already holds the port, change `http.port`. Not verified: the exact message the .NET web server prints when a port is taken. <!-- cites: src/Chargehand/Onboarding/Doctor.cs -->

### My MCP client times out before the run finishes

A run can take minutes, longer than many clients wait. Use a task, or call `result` with the run id; both return the id before the timeout ([MCP guide](mcp.md#the-run-id-before-a-client-timeout)). <!-- cites: tests/Chargehand.Tests/McpTests.cs -->

## Docker install

### Compose says `set CHARGEHAND_API_KEY in .env (openssl rand -hex 32)`

`CHARGEHAND_API_KEY` is empty in `.env`. Generate one with `openssl rand -hex 32` and set it. <!-- cites: deploy/compose/compose.yaml -->

### The server restarts in a loop or exits at start

Read `docker compose logs chargehand`. The usual causes are no model credential in `.env` (it must be exactly one of `ANTHROPIC_API_KEY` and `CLAUDE_CODE_OAUTH_TOKEN`), or `profile.json` missing next to `compose.yaml`. When it is missing, Docker creates a directory of that name: remove it and copy a template ([install](install.md#if-something-fails)). <!-- cites: deploy/compose/compose.yaml -->

### `dubious ownership` or `permission denied` on a checkout

The checkout is not owned by uid 1654, the image's user. Clone it as in [install step 3](install.md#3-repositories-and-the-driven-directory), or `chown -R 1654:1654` it. <!-- cites: deploy/compose/compose.yaml -->

### The runner exits at start with a usage line

`CHARGEHAND_RUNNER_KEY` is missing, or the session image is given as a tag. The runner starts only images given by digest: run `./pin-digests.sh <version>`. <!-- cites: src/Hosts/Chargehand.Hosts.Runner/RunnerCli.cs -->
<!-- cites: deploy/compose/pin-digests.sh -->

### `container_unavailable`, `credential_unavailable`, `session_failed`, `push_rejected` on a driven batch

`container_unavailable`: the runner cannot reach the engine; read `docker compose logs docker-proxy` and check `DOCKER_SOCKET`. `credential_unavailable`: set `driven.push_secret`, or install a GitHub App on the repository and set `driven.integrator` (`app_id`, `private_key_secret`). `session_failed` and `session_stalled`: read the session log artifact, then send the task again with a narrower goal. `push_rejected`: check the push credential and that the branch `chargehand/<run>` is free. [The driven guide](driven.md) covers each stage. <!-- cites: src/Chargehand.Server/Console/InboxCatalog.cs -->
<!-- cites: deploy/compose/compose.yaml -->

## The report bundle

`chargehand report` writes a markdown file you paste into an issue. `--stdout` prints it instead, `--out <file>` names it, and `--redact <word>` (repeatable, or `CHARGEHAND_REPORT_REDACT=word,word`) hides a project or company name as well.
<!-- cites: src/Chargehand/Onboarding/ReportCli.cs -->

| in the bundle | left out of it |
|---|---|
| `chargehand`, OS, .NET, `claude`, `opencode`, `codex`, `git`, `docker` and `node` versions | the values of every environment variable: it says only whether `ANTHROPIC_API_KEY` and the like are set |
| the doctor's lines | keys of any shape (`sk-`, GitHub, Slack, AWS, JWT, private key blocks, long random strings) |
| your profile, with field names and numbers kept | secret item names, account names, memory namespaces and the names of MCP servers (renamed `server-1`, ...) |
| the last run: run id, node kinds, models, tokens, latency, status and error code | the request text, prompts, claims and file contents |
| paths under system directories such as `/usr` | your home directory, other absolute paths, your user name, host name, IP addresses, e-mail addresses, and the host and query of every URL |

A test plants a key of each shape, a home path, a private host and a private name in a profile and a run log, and fails when any of them is in the bundle. It cannot know your own names, so read the file before you post it, and add `--redact` for a name it should hide.
<!-- cites: tests/Chargehand.Tests/SupportBundleTests.cs -->

## Report a problem

If a fix above does not work, or the message is not listed, run `chargehand report` and open an issue: https://github.com/Egoushka/chargehand/issues/new/choose. Three forms exist ([.github/ISSUE_TEMPLATE/](../../.github/ISSUE_TEMPLATE/)): <!-- cites: .github/ISSUE_TEMPLATE/config.yml -->
<!-- cites: src/Chargehand/Onboarding/ReportCli.cs -->

- [Setup problem](https://github.com/Egoushka/chargehand/issues/new?template=setup.yml): install, `doctor` or a first run that fails. Paste the report. <!-- cites: .github/ISSUE_TEMPLATE/setup.yml -->
- [Bug](https://github.com/Egoushka/chargehand/issues/new?template=bug.yml): something behaves differently from the docs or an ADR. <!-- cites: .github/ISSUE_TEMPLATE/bug.yml -->
- [Idea](https://github.com/Egoushka/chargehand/issues/new?template=idea.yml): a change in behaviour, schema or architecture. <!-- cites: .github/ISSUE_TEMPLATE/idea.yml -->

For a bug, include what happened with the command and its output, what you expected, and the versions: the chargehand release or commit, the runtime version (`claude --version` or `opencode --version`), and your OS and .NET SDK. Scrub host names, keys and session ids first: the repository is public. A break of a documented surface goes in an issue labelled `compat` ([stability](stability.md#how-to-report-a-break)). For a security problem, read [SECURITY.md](../../SECURITY.md) before posting. You can also ask in [Discussions](https://github.com/Egoushka/chargehand/discussions/new?category=q-a). <!-- cites: SECURITY.md -->
