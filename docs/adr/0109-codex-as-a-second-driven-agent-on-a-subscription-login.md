# 0109. Codex as a second driven agent, on a subscription login

- Status: accepted
- Date: 2026-12-08

## Context

A driven session (issue to branch to pull request) runs Claude Code and nothing else: `DrivenRun` refuses a profile
without a `claude_code` block, the container template passes only `ANTHROPIC_*` and `CLAUDE_CODE_*` variables, and the
in-container driver builds Claude's argument list and reads Claude's stream. Codex is reachable only as an ACP research
worker on an API key (ADR 0086, decision 9), which cannot write and cannot run on a ChatGPT plan.

The first outside user runs Codex CLI on a ChatGPT subscription and will not pay per token. For him chargehand has no
way in. Everything after the agent stops (bundle, handover, checks, pull request, integrator) is already agent-neutral.

Facts checked against the Codex source (openai/codex, `codex-rs/exec` and `codex-rs/login`, 2026-12-08):

- `codex exec --json` prints one JSON object per line: `thread.started` (with `thread_id`), `turn.started`,
  `turn.completed` (with `usage`: `input_tokens`, `cached_input_tokens`, `output_tokens`, `reasoning_output_tokens`),
  `turn.failed`, `item.started|updated|completed`, `error`. `codex exec resume <thread_id>` continues a thread.
- A ChatGPT login is a file, `$CODEX_HOME/auth.json`. Codex refreshes the tokens and writes the file back by
  writing a temporary file beside it and renaming it over the old one. A bind mount of the single file would make
  that rename fail, so the directory is what has to be mounted, writable.
- The stream carries no dollar figure and no share of the plan's usage window.

## Prior art

- Query: "codex exec headless subscription auth.json container orchestrator"
- Coverage: miss
- Facts: none. The Codex source was read instead (the three facts above).

## Options

1. Allow a login on the ACP worker. Small, but ACP workers are read-only research workers; the user needs writing
   sessions that end in a pull request.
2. A classic `IWorkerRuntime` for Codex. Writes, but ends at a local branch: intake never takes that path.
3. A second agent inside the driven session's driver: the driver asks an agent object for the command line, reads the
   stream through it and asks it whether a failure was a usage limit. Claude Code is the first, Codex the second.
4. Put the ChatGPT tokens behind the egress gateway as with Claude. Keeps the token out of the container, but the
   gateway would have to speak the ChatGPT backend's wire format and refresh tokens Codex believes it owns.

## Decision

Option 3.

- **Seam.** `ISessionAgent` in `Chargehand.Modules.Sessions`: `Name`, the argument list for a first turn and for a
  resumed one, the fold of one stream line into the session tally, the usage-limit test, and the secret variable
  names. `ClaudeCodeAgent` holds today's behaviour unchanged; `CodexAgent` is new. `SessionCommand` carries the agent.
- **Selection.** `driven.agent` in the profile: `claude_code` (the default, so every existing profile is unchanged) or
  `codex`. `codex` needs a `codex` block.
- **The `codex` block.** `version` (the pinned CLI version the image must carry), and exactly one credential:
  `home` (a directory on the runner's host that holds the `auth.json` a `codex login` wrote) or `api_key_secret` (a
  secret item name, passed as `CODEX_API_KEY`). `model` is optional.
- **The login in the container.** With `home`, the directory is mounted writable at the session's `CODEX_HOME`, so a
  token refresh survives the session. This is weaker than Claude's subscription mode, where the token never enters the
  container: a session's code can read the login. It is accepted for a subscription the operator owns and runs on his
  own machine, and it is said in the guide and by `doctor`. Sessions on one login run one at a time per `home`
  (two refreshing the same file at once can invalidate each other's refresh token); the limit comes from the number
  of distinct homes configured, not a fixed count.
- **What the agent is told.** Codex has no plugin directory: the `change` skill's text is sent as the prompt, the
  system prompt file is appended to it, and chargehand's MCP server is given with `-c mcp_servers.chargehand...`.
  Codex runs with its own sandbox off (`--dangerously-bypass-approvals-and-sandbox`) because the session container is
  the sandbox, exactly as Claude runs with `dontAsk`.
- **Money and caps.** A `home` login is a subscription credential: the dollar caps do not count it (ADR 0100), and
  since Codex reports no share of the plan's window, the percentage caps cannot hold on it either. `doctor` says so.
  An `api_key_secret` run is priced from the token counts and the profile's price table; a model with no price is
  refused under a dollar cap (`runtime_uncapped`, as ADR 0086 decision 10 does for ACP). Codex writes the usage only in
  `turn.completed`, when a `codex exec` process ends, so the token and dollar caps are checked between turns, not during
  one; a single turn can pass a cap and the session's wall clock bounds it. Claude Code is bounded mid-turn; this is a
  known weaker bound, accepted because the stream gives nothing finer.
- **Image.** `images/session` takes `ARG CODEX_VERSION` and installs `@openai/codex` beside Claude Code; the driver
  refuses to start when the binary's version is not the pinned one.

## Consequences

- A profile with `driven.agent: codex` and a `codex.home` runs issue-to-PR work with no Anthropic credential at all.
- The API fallback (ADR 0096 and the gateway's batch fallback) stays Claude-only; a Codex session that hits its plan's
  limit waits and resumes, it does not fall back to a key.
- The goal-reminder hook is a Claude hook; Codex sessions do not have it. The check gate still re-prompts.
- The login directory is mounted whole and writable, so a session's code can also write the files Codex reads from it on its next start (`config.toml`, `AGENTS.md`) and leave transcripts there. The operator keeps one directory per login that only chargehand uses. A per-session copy of `auth.json`, copied back under the home's lock, would remove this and is the first thing to build if a login ever serves more than one trust domain.
- The one-session-per-login rule is held by a slot table in the server process. After a server restart the table is empty: a session container still running is taken back first, but a queued task on the same login can reach the table before it does, and the two overlap until the older one ends. A restart with two batches on one login is the only way in; a per-login lock that outlives the process is the fix if it is ever seen.
- Egress: the session needs the ChatGPT backend and the OpenAI auth host on its allowlist; the hosts are named in the
  `codex` agent, not in a profile.

## Reopen if

- Codex ships a way to keep the login outside the working container (an auth proxy, a token broker).
- Codex's stream starts carrying the plan's usage window: then the percentage caps apply and the "uncapped" warning goes.
- A third agent arrives and `ISessionAgent` does not fit it.
