#!/usr/bin/env bash
# Runs the unit tests of Rust/Bootstrap/src/utils/host_diag.rs, dotnet_version.rs, crash_format.rs,
# startup_status.rs, asset_state.rs, launch_options.rs and hooks/arm64_target.rs on the host.
# The Bootstrap crate itself only builds for Android, so these dependency-free modules are compiled in a throwaway crate.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
command -v cargo >/dev/null || { echo "SKIPPED: cargo not found (host_diag tests not run; not counted as passed)"; exit 0; }
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
mkdir -p "$T/src"
printf '[package]\nname = "host_modules"\nversion = "0.0.0"\nedition = "2021"\n' > "$T/Cargo.toml"
for m in host_diag dotnet_version crash_format startup_status asset_state launch_options; do cp "$ROOT/Rust/Bootstrap/src/utils/$m.rs" "$T/src/$m.rs"; done
cp "$ROOT/Rust/Bootstrap/src/hooks/arm64_target.rs" "$T/src/arm64_target.rs"
printf 'pub mod host_diag;\npub mod dotnet_version;\npub mod crash_format;\npub mod startup_status;\npub mod asset_state;\npub mod launch_options;\npub mod arm64_target;\n' > "$T/src/lib.rs"
cd "$T"
cargo test 2>&1 | grep -E "^test result|^test .* (FAILED|failed)|panicked" | sed "s/^/host_diag+dotnet_version+crash_format+startup_status+asset_state+launch_options+arm64_target: /"
cargo clippy --quiet --all-targets -- -D warnings
echo "clippy: clean"
