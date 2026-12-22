# Contributing

Thanks for looking. The project is pre-alpha; open an issue before a large change. Not contributing, only stuck or curious: see [SUPPORT.md](SUPPORT.md).

## Ground rules

- **Commits** follow [Conventional Commits](https://www.conventionalcommits.org/):
  `type(scope)?: subject`, types `feat fix docs style refactor perf test build ci chore revert`.
  A `commit-msg` hook and CI enforce it.
- **Decisions** that change architecture get an ADR in `docs/adr/` (copy `template.md`).
- **Schemas** are versioned by major in the path (`schemas/result/v1/`). A breaking change is a
  new major directory, never an edit of a published one. A test compares every schema with the latest `v*` tag and
  fails on a removed property, a new required one, a narrowed type or enum, or a tighter constraint.
- **No private configuration in the repository.** Code talks to an OpenCode server URL and uses
  `provider/model` ids from a profile. Your profile goes in `profiles/local.json` (gitignored);
  `profiles/example.json` holds placeholders only. Secrets are referenced by name, never stored.

## Sign-off

Contributions come under the [Developer Certificate of Origin](https://developercertificate.org/). Sign off every
commit with `git commit -s`; the `Signed-off-by` line certifies that you wrote the change or may submit it under the
project's license.

The sign-off also lets the maintainer, who holds the copyright in the relicensable code, keep licensing it: versions after v0.19.19 are under FSL-1.1-ALv2 (see [NOTICE](NOTICE)), and by signing off you agree your contribution may be distributed under that license and under Apache-2.0 when a version converts. Commits without a `Signed-off-by` line are not merged.

## Setup

```bash
lefthook install                           # commit hooks: agent-checks, denylist, betterleaks
cp .private-terms.example .private-terms   # then list your own private terms
```

The `pre-commit` hook needs [betterleaks](https://betterleaks.com) and blocks commits
that match `.private-terms`. Don't bypass it with `--no-verify`. In a linked worktree the hooks use the main
checkout's `.private-terms`; there is nothing to copy.

## Testing policy

A change to behaviour comes with tests in the same pull request:

- **New or changed functionality** gets unit tests. Add an integration test when it crosses a boundary such as HTTP,
  storage or a child process.
- **A bug fix** starts with a regression test that fails without the fix.
- **Documentation, comments and other changes that alter no behaviour** need no new test. If you change behaviour and
  cannot test it, say why in the pull request.

Tests live here:

| Code | Tests |
| --- | --- |
| .NET (`src/`) | the matching xUnit project under `tests/` |
| Web console (`web/console/`) | Vitest `*.test.ts(x)` files in `src/`, Playwright specs in `e2e/` |
| Rust (`native/diffscan/`) | `cargo test` |
| Scripts (`scripts/`) | `scripts/tests/` |

CI runs the tests on each pull request that touches more than prose, and a failing test fails the `ci-gate` job. The
`agent-checks` workflow also rejects added lines that skip or empty tests. CI does not measure coverage, so reviewers
may ask for tests that are missing.

## Build and test

```bash
dotnet build
dotnet test
dotnet format --verify-no-changes
```

To run one test class while you work:

```bash
dotnet test tests/<Project> --filter <TestClass>
```

For the web console, run `npm ci --ignore-scripts`, `npm test` and `npm run build` in `web/console`. The Playwright
specs run against that build: `npx playwright install chromium` once, then `npm run test:e2e`.

Before you push, `scripts/check.sh` runs the local checks, including the console steps when Node is installed.
