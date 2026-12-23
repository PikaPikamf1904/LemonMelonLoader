#!/usr/bin/env bash
# Host-side verification: unit/regression tests + quick benchmark equivalence check.
# Usage: tools/test.sh [--full]   (--full runs the whole 1k..50k benchmark and writes results)
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"
: "${DOTNET_ROOT:=$HOME/.dotnet}"
export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

tools/test-check-so-deps.sh
tools/test-package.sh
tools/test-framework-layout.sh
tools/test-host-diag.sh
tools/test-il2cpp-exports.sh
tools/apk/test-check-game-libs.sh
tools/device/test-device-tools.sh
tools/device/test-emulator-loop.sh
tools/device/test-emulator-scenario.sh
tools/device/test-run-tablet-tests.sh
tools/device/test-smoke-test.sh
tools/perf/test-compare-sessions.sh
tools/perf/test-emulator-metrics.sh
tools/perf/test-compare-apks.sh
tools/mod-compat/test.sh
tools/install/test.sh
make -C Runtime/tests/signal-model test
Runtime/tests/runtime-contract/test.sh
Runtime/tests/mono-harmony/run.sh
Runtime/tests/mod-loading/run.sh
Runtime/tests/asset-stream/run.sh
Runtime/tests/signal-chaining/run.sh
Runtime/tests/gc-suspend/run.sh
Runtime/tests/assembly-generation/run.sh
dotnet test Performance/MelonLoader.Performance.Tests -c Release -p:SolutionDir="$ROOT/"
dotnet build Performance/Benchmarks/LemonBench -c Release -p:SolutionDir="$ROOT/"
BENCH=Performance/Benchmarks/LemonBench/bin/Release/net8.0/LemonBench
if [ "${1:-}" = "--full" ]; then
  mkdir -p Performance/Benchmarks/results
  "$BENCH" --sustained-seconds 60 --micro --out Performance/Benchmarks/results/host-results.md
else
  # Exit code 2 means baseline and optimized simulations diverged.
  "$BENCH" --agents 1000,5000 --frames-scale 0.25
fi
