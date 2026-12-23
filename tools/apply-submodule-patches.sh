#!/usr/bin/env bash
# Applies External/patches/<submodule>/*.patch to the checked-out submodules. Idempotent: a patch that is already
# applied is skipped; one that neither applies nor reverses cleanly fails the build.
# The submodules stay pinned to their upstream LemonLoader commits; these patches carry the fixes on top.
#   MonoMod  0001  .NET 9+ Mono reflection-emit compatibility (RuntimeLocalBuilder, _dynamicILInfo/_mhandle field
#                  names, custom modifiers on imported method signatures)
#   HarmonyX 0001  RuntimeLocalBuilder backport
#   Cpp2IL   0001  concrete generic method bodies are read on first use (not needed for dummy DLLs; most of the model
#                  build time), ResetInternalState really releases the model, and RVAs in ELF files are not file offsets
#   Il2CppInterop 0001  hooks and injected classes pass structs that hold references the AArch64 way; injected classes
#                  tell the collector about their references and align them; array and injected-field writes use the
#                  write barrier of the incremental collector; the cross-reference scan is complete and faster
#   JNISharp 0001  NewObject releases its local reference on the thread that made it, not on the finalizer thread
# Usage: tools/apply-submodule-patches.sh [--check]   (--check: report state, change nothing; exit 1 if not applied)
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
CHECK=0; [ "${1:-}" = "--check" ] && CHECK=1
status=0
for dir in "$ROOT"/External/patches/*/; do
  sub="$(basename "$dir")"
  for p in "$dir"*.patch; do
    [ -e "$p" ] || continue
    name="$sub/$(basename "$p")"
    if git -C "$ROOT/External/$sub" apply --reverse --check "$p" 2>/dev/null; then
      echo "patch $name: already applied"
    elif [ "$CHECK" = 1 ]; then
      echo "patch $name: NOT applied"; status=1
    elif git -C "$ROOT/External/$sub" apply --check "$p" 2>/dev/null; then
      git -C "$ROOT/External/$sub" apply "$p"; echo "patch $name: applied"
    else
      echo "patch $name: does not apply to External/$sub ($(git -C "$ROOT/External/$sub" rev-parse --short HEAD))" >&2
      exit 1
    fi
  done
done
exit $status
