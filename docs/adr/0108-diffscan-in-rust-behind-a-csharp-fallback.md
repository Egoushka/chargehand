# 0108. DiffScan runs in Rust when the library is there, in C# when it is not

- Status: accepted
- Date: 2026-12-08

## Context

Owner rule: new code is Rust; existing code moves to Rust module by module where a gain shows (issue #1185). `DiffScan` (ADR 0039, 0059) is the first slice: pure text and regex work with no I/O, no state and a small public API (`Scan`, `ScanText`, `Redact`, `CiPaths`). Measured on one 1.6 MiB diff (20 000 added lines, `scripts/bench-diffscan.sh`): the Rust call is faster than the .NET generated regexes by a margin that is real but modest, because the diff crosses the boundary as JSON; per Scan on that diff, 200 runs, two runs each: C# 16,529,662 and 21,270,659 ns; Rust 14,974,151 and 14,154,028 ns (about 10 to 35% faster, noisy). The Rust call alone is about 6.5M ns, so roughly half of the Rust time is JSON marshalling. Source: `scripts/bench-diffscan.sh`, 2026-12-08. Not measured: live container CPU/RSS (the Dockerfile Rust stage was not built, no docker on the devbox).

## Prior art

Not searched: a P/Invoke to a `cdylib` is the stock .NET route to Rust; the choice here is the shape of the seam, not a new technique.

## Options

1. Port and drop the C#: smallest code, but a missing or unloadable library breaks the push backstop. Rejected: the backstop must never fail open.
2. Rust library, C# kept as fallback: nothing breaks when the library is absent; two implementations to keep equal.
3. Rust as a separate process: no native loading, but a process per scan.

## Decision

Option 2. `native/diffscan` is a Rust crate (`cdylib` + `rlib`) with one C function, `diffscan_call(json) -> json`, and `diffscan_free`. Findings carry a pattern name and a path, never the matched text, as before. `DiffScan`'s public API is unchanged; `DiffScanNative` loads `libchargehand_diffscan.so` from beside the assemblies (or the path in `CHARGEHAND_DIFFSCAN_NATIVE`; `off` disables it) and every call that cannot be answered natively (library missing, error reply, a string that is not valid UTF-16) runs the C# code. `Redact` receives each literal's JSON-escaped form from C# (`JsonEncodedText`), so the escaping stays the serializer's.

Parity is a test, not a hope: `DiffScanContract` runs every case against both backends, and the native half fails (does not skip) when the library does not load. Two C# semantics are reproduced on purpose: literal length counts UTF-16 units, and `$` also matches before a final newline.

The Kernel project builds the crate when `cargo` is on the path (`-p:SkipNativeBuild=true` skips it); the Dockerfile builds it in its own stage and copies the `.so` next to the app. Deploys stay manual.

## Consequences

- Two implementations of one scanner until the C# one is removed; the contract tests are what keeps them equal.
- A build host without `cargo` gets a warning and the C# backend; the native contract tests fail there on purpose.
- The Rust `regex` crate has no look-ahead: the private-key block `(?=")` alternative is written out by hand in `redact_private_keys`.

## Reopen if

The measured gain on real diffs stays small enough that the second implementation costs more than it saves, or a platform appears that cannot load the library (then the C# path is the product and this seam is dead weight).
