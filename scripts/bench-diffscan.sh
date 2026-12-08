#!/bin/sh
# ns per DiffScan.Scan for the C# and the Rust backend on the same large diff (ADR 0108). Prints two lines starting "BENCH".
set -eu
cd "$(dirname "$0")/.."
: "${TMPDIR:=$(pwd)/.tmp}"; mkdir -p "$TMPDIR"; export TMPDIR
dotnet test tests/Chargehand.Kernel.Tests -c Release --filter DiffScanBenchmarkTests --logger "console;verbosity=detailed" 2>&1 | grep -E "BENCH|^ *(diff|C#|Rust):|Passed!|Failed" || true
