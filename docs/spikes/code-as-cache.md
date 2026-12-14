# Spike: code as cache, on the action log

> Recorded from the spike branch `spike/code-as-cache` (pull request 1100, closed unmerged on 2026-12-14). The design file, the contract tests and the
> regenerated code this page names were not merged: they stay on that branch.

**Verdict: pass, for leaf code only.** A fresh builder regenerated `ActionLog` and `ReplayCli` from a design file
alone. All 16 contract tests passed on the first round, the build was clean, and nothing was fixed by hand. The pass
says nothing yet about code with real dependencies or I/O (see "Next rung").

## The bet

The design (parts, contracts, connections) is the source, and code is a cache regenerated from it. If that holds, you
change the design and the code follows.

## What was regenerated

`src/Modules/Chargehand.Modules.Journal/Api/ActionLog.cs`: `ActionLog` (an `ActionEvent` becomes an `events/v1` JSON
line, appended to `actions.jsonl`, with a read-only replay) and `ReplayCli` (`chargehand runs replay`).

Why this one: it is pure code with no NuGet or chargehand dependency, one public contract, a published schema to check
against, and two real callers (Sessions and Handover). This is the easiest case for regeneration, so the pass is a floor
and not a ceiling. `DrivenJournal` was rejected for this rung because it wraps an external library whose semantics the
builder would have to discover.

## Method

1. Wrote the design: `Api/ActionLog.design.md` (140 lines). It covers the purpose, the signatures, a field-by-field
   envelope table, the invariants, the error cases, the dependencies, the callers and the repo rules that bind the code.
2. Pinned the contract where the existing tests left it open: `tests/Chargehand.Modules.Journal.Tests/ActionLogContractTests.cs`
   (11 tests, all green against the original code before deletion). The gaps they close:
   - the `events/v1` schema accepts either actor kind, any `run:` scope and any time offset, so a golden line pins the
     property order, UTC conversion, millisecond truncation, the actor-kind rule and the omitted `input_sha256`;
   - Append writes UTF-8 without a BOM, ends each line with LF, and never creates the directory;
   - Replay skips blank and whitespace-only lines without numbering them, and marks non-object, non-string-`type` and
     truncated JSON as not an event;
   - the CLI sends its usage and missing-file messages to the error writer, prints nothing for an empty log, and rejects
     null arguments.
3. Recorded a behaviour probe of 18 inputs that no test pins (escaping of non-ASCII, `<>&'"`, U+2028 and emoji;
   `DateTimeOffset.Min/MaxValue`; `x/Session` casing; duplicate keys; BOM-prefixed, commented and trailing-comma lines;
   lazy vs eager null check; a directory passed to the CLI; null and empty paths). The probe lived outside the repo.
4. Deleted the implementation, moved `ActionEvent` to its own file and committed (`a637672`). Removed every compiled
   copy of the module and locked the saved original, so the builder could not read either.
5. A fresh `general-purpose` subagent got only the design, `ActionEvent.cs`, the csproj, one style example and the
   commands. It had no tests, no callers, no git and no original.
6. Ran the build and tests independently afterwards.

## Numbers

| Measure | Value |
|---|---|
| Rounds | 1 (no failed build or test round) |
| Hand fixes | 0 |
| Builder | Sonnet; Opus was blocked by the setup's model guard and was not needed |
| Builder tokens / tool calls / time | 42.9k / 7 / 85 s (from the subagent's usage line) |
| Cost | not visible; under $1 at Sonnet list price, whatever the input/output split |
| Wall time, delete to green | 125 s |
| Code size | original 89 non-blank, non-doc lines; regenerated 120 (house brace style, one extracted iterator) |
| Line diff vs original | 26 lines removed, 70 added (`diff`, doc comments included) |
| Design size | 140 lines for 89 lines of code |
| Tests after | Journal 23/23; Sessions and Handover only the 3 failures they had before the spike (container and git tests); Architecture 71/71 |
| Build | CLI 0 warnings with `-warnaserror`; `dotnet format --verify-no-changes` clean; whole solution: only the devbox Coyote step (`MSB3073`), no C# error |
| Behaviour probe | 17 of 18 identical, byte for byte |

## What the design had to say that the code alone did not

- **Why**: the log is append-only, replay is read-only, and secrets never enter (the summary is redacted upstream and
  the input exists only as a hash). The code enforces none of this; it only happens to follow it.
- **What is a format and what is an accident**: property order and time format are on-disk format that a reader may diff.
  The code reads the same either way.
- **Where validation lives**: the callers' tests check the schema, and this class validates nothing. Read alone, the code
  looks like a missing check.
- **Which failures are intended**: a missing directory throws and is not created. In the code that is an absence, and in
  the design it is a rule.
- **Who calls it**: the code does not know that it has two producers and one CLI consumer.

## What the tests missed (behaviour changed, tests stayed green)

1. `Replay(null)` used to throw on the first enumeration (iterator method). It now throws at the call (eager guard plus
   a private iterator). The design allowed both ("at the latest"). Harmless here, and arguably better.
2. A `null` element inside `lines` used to throw `NullReferenceException` (`l.Trim()`). It is now skipped as blank
   (`string.IsNullOrWhiteSpace`). The probe did not cover this either; it was found by reading the diff. No caller
   passes null lines (`File.ReadLines` never yields null).

Both were outside the design. The builder picked the conventional choice each time, and nothing caught the change.

## Next rung (not run)

A capability with real dependencies or I/O, e.g. `DrivenJournal` (a wrapper over the `Switchknife.Journal` NuGet package)
or a handover step (git, a container, the pull-request API). Expected to break:

- **Semantics of the dependency.** `DrivenJournal.BeginAsync` records an intent by cancelling inside a step, because the
  library has no intent-only call. A design that says "record the intent" without that trick yields code that will not
  compile against the library or will not leave the step open. The design has to carry the dependency's behaviour, not
  only its own contract.
- **Tests that encode the old call order.** Fakes for git, containers and PRs assert specific calls, so a correct but
  different regeneration fails and one that matches the fakes stays green while it is wrong against the real system.
- **Green means less.** The container and git tests already fail on this box, so the parts that matter most for I/O are
  the ones no one can check here.
- **Hallucinated APIs.** With no library source visible, the builder will guess member names; expect more than one round.

## Lessons for a design-first workflow

1. **At leaf level the design becomes pseudo-code.** It took 140 lines of design to pin 89 lines of code, and the
   regeneration came out nearly line-for-line like the original. Nothing was saved in size. The design is worth having
   for the why, the invariants and the caller map, which the code cannot hold. Moving parts at the system level will not
   regenerate code by itself: each part still needs a contract this precise underneath.
2. **The tests are the source, not the prose.** The published schema accepted outputs the callers would have read
   wrongly, so 11 tests had to be added before deletion was safe, and two behaviour changes still passed. Each part needs
   a contract suite plus a differential probe (old vs new on edge inputs), or "green" stops meaning "the same".
3. **The difficulty is in the dependencies, not the model.** Sonnet regenerated pure code from a precise design on round
   one, in under two minutes, and Opus was never needed. The open question is whether a design can carry enough of the
   outside world (library semantics, I/O order, failure modes) for the next rung to pass too.
