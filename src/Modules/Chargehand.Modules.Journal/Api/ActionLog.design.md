# ActionLog: design

The source for `ActionLog.cs`. The code is regenerated from this file; when they disagree, this file wins.

## Purpose

A driven run (ADR 0090, first slice) records every action it takes: each tool call of the agent session and each
handover step (verify, push, pull request). It writes them to `actions.jsonl` in the run's output directory, one
`events/v1` envelope (`schemas/events/v1/events.schema.json`, a CloudEvents 1.0 profile) per line, in the order the
actions happened. `chargehand runs replay <actions.jsonl>` reads the file back and prints the steps. Replay is
read-only: it never writes, reorders or repairs the file.

## Parts

| Part | Kind | Role |
|---|---|---|
| `ActionEvent` | `public sealed record` (kept, `ActionEvent.cs`) | one recorded action, built by the callers |
| `ActionLog` | `public static class` | turns an event into a line, appends it, replays a log |
| `ReplayCli` | `public static class` | the `runs replay` command over `ActionLog.Replay` |

All three are in namespace `Chargehand.Modules.Journal.Api`, project `src/Modules/Chargehand.Modules.Journal`.

## Public contract

```csharp
public sealed record ActionEvent(string Id, string Source, string Type, string Subject, DateTimeOffset Time,
    string Run, string Summary, string Effect, string? InputSha256 = null);   // exists; do not change

public static class ActionLog
{
    public const string FileName = "actions.jsonl";
    public const string Contract = "events/v1";
    public static string Line(ActionEvent e);
    public static void Append(string directory, ActionEvent e);
    public static IEnumerable<string> Replay(IEnumerable<string> lines);
}

public static class ReplayCli
{
    public const string Usage = "usage: chargehand runs replay <actions.jsonl>";
    public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error);
}
```

### `Line(e)`: the envelope as one line of compact JSON

Properties in this order, all written as JSON strings, no whitespace between tokens:

| # | Property | Value |
|---|---|---|
| 1 | `specversion` | `"1.0"` |
| 2 | `id` | `e.Id` |
| 3 | `source` | `e.Source` |
| 4 | `type` | `e.Type` |
| 5 | `subject` | `e.Subject` |
| 6 | `time` | `e.Time` converted to UTC, formatted `yyyy-MM-dd'T'HH:mm:ss.fff'Z'` with the invariant culture: always three fraction digits, truncated, not rounded |
| 7 | `datacontenttype` | `"application/json"` |
| 8 | `data` | object: `summary` = `e.Summary`; then `input_sha256` = `e.InputSha256` only when it is not null (a null hash leaves the property out; it is never written as JSON `null`) |
| 9 | `correlationid` | `e.Run` |
| 10 | `actor` | object, in order: `kind` = `"agent"` when `e.Source` ends with `/session` (ordinal, case-sensitive), else `"service"`; `id` = `e.Source`; `run` = `e.Run` |
| 11 | `effect` | `e.Effect` |
| 12 | `scope` | `"run:" + e.Run` |

The line has no trailing newline.

### `Append(directory, e)`

Appends `Line(e) + "\n"` to `Path.Combine(directory, FileName)`, encoded UTF-8 **without a BOM**. Creates the file when
missing; never creates the directory. Each call opens, writes and closes the file: no handle is kept between calls.

### `Replay(lines)`

Yields one string per non-blank line, in input order. A line is blank when it is empty or only whitespace; blank lines
are skipped and do not take a number. Numbering starts at 1 and counts every non-blank line, events or not.

For line number `n`:
- The line parses as JSON, its root is an object, and it has a `type` property whose value is a string:
  `"{n} {time} {type} {subject}: {summary}"`, where
  - `time` and `subject` are the root properties of that name when they are strings, else `-`;
  - `summary` is `data.summary` when `data` is an object and `summary` in it is a string, else the empty string.
- Anything else (not JSON, a non-object root, no `type`, a non-string `type`): `"{n} (not an event)"`.

A malformed line never stops the replay and never throws.

### `ReplayCli.Run(args, output, error)`

- `args.Count != 1`: writes `Usage` as one line to `error`, returns 2.
- `args[0]` is not an existing file: writes `"{args[0]}: no such file"` as one line to `error`, returns 2.
- Otherwise writes each `Replay` line of the file as one line to `output` and returns 0. An empty file prints nothing.
- Writes nothing to `output` on an error path, and never writes to the file.

## Dependencies

BCL only: `System.Text.Json` (`Utf8JsonWriter`, `JsonDocument`), `System.IO`, `System.Text`, `System.Globalization`. No
NuGet package, no other chargehand project, no reflection-based JSON serialisation (hosts publish with Native AOT).

## Invariants

1. One event, one line: `Line` never contains a newline character; JSON escaping makes this true for any field value.
2. Append-only: the log grows by exactly one line per `Append`; nothing in this capability rewrites or truncates it.
3. Order is write order: `Replay` reports steps in file order and never sorts.
4. Replay is pure: it reads only what it is given, writes nothing.
5. Stable across versions: the property order and time format above are the on-disk format; a reader may diff logs
   byte for byte.
6. No secret enters through here: `Summary` is already redacted by the caller, and the full tool input is present only
   as its SHA-256 (`InputSha256`). This class adds nothing that is not in the event.

## Error cases

| Call | Input | Result |
|---|---|---|
| `Line` | `e` is null | `ArgumentNullException` |
| `Append` | the directory does not exist | `DirectoryNotFoundException` (from the file system; not caught) |
| `Replay` | `lines` is null | `ArgumentNullException` (by the time the sequence is enumerated, at the latest) |
| `Replay` | a line that is not an event | `"{n} (not an event)"`, never an exception |
| `ReplayCli.Run` | `args`, `output` or `error` is null | `ArgumentNullException` |
| `ReplayCli.Run` | wrong argument count / missing file | message on `error`, exit 2 |

Field values are not validated here: the schema check runs in the callers' tests (`ContractSchemas.Validate`).

## Callers

- `Chargehand.Modules.Sessions` (`SessionDriver.Run.cs`, `SessionActions.cs`): one `chargehand/session` event per tool
  call, `type` `chargehand.tool.called`.
- `Chargehand.Modules.Handover` (`Handover.Steps.cs`): one `chargehand/handover` event per finished step.
- `Chargehand.Cli` (`Program.cs`): `runs replay` calls `ReplayCli.Run(args, Console.Out, Console.Error)`.

## Repo rules that bind the code

Warnings are errors; `dotnet format --verify-no-changes` must pass; files under 400 lines, methods under cyclomatic
complexity 16; public types only in the `.Api` namespace; XML doc comments on public members (the repo's style is
one-line `<summary>` that says what, not how).

## Tests that hold this contract

- `tests/Chargehand.Modules.Journal.Tests/ActionLogContractTests.cs`: property order, time format, actor kind, absent
  hash, append bytes, blank-line numbering, not-an-event cases, CLI messages and exit codes, null arguments.
- `tests/Chargehand.Modules.Sessions.Tests/ActionLogTests.cs`: every line validates against `events/v1`; a recorded
  run replays to the expected steps; replay leaves the file byte-identical.
- `tests/Chargehand.Modules.Handover.Tests/HandoverActionLogTests.cs`: handover steps appear in order.
