#!/usr/bin/env bash
# Regression tests for the "It was not possible to find any compatible framework version" startup failure.
#
# Part 1 (always runs): tools/check-framework-layout.py on synthetic dotnet/ folders.
# Part 2 (host hostfxr): reproduces the failure with the real hostfxr from a host .NET 10.0.16 install: a framework
#   directory without Microsoft.NETCore.App.deps.json is ignored (exit 150 = 0x96, FrameworkMissingFailure), and the
#   same layout with the file resolves the shipped runtimeconfig (net8 request, rollForward LatestMajor) to 10.0.16.
#   Needs a host dotnet with runtime 10.0.16 (DOTNET_ROOT, default ~/.dotnet) and a built MelonLoader runtimeconfig;
#   otherwise prints SKIPPED (never PASS). This is host hostfxr, not the Android binary.
set -uo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
CHECK="$ROOT/tools/check-framework-layout.py"
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
pass=0; fail=0
ok(){ echo "PASS: $1"; pass=$((pass+1)); }
no(){ echo "FAIL: $1"; fail=$((fail+1)); }
expect(){ # name expected_rc dir
  local out rc; out="$(python3 -I "$CHECK" "$3" 2>&1)"; rc=$?
  if [ "$rc" = "$2" ]; then ok "$1"; else no "$1 (rc=$rc, wanted $2): $out"; fi
}

make_layout(){ # dir
  local fx="$1/shared/Microsoft.NETCore.App/10.0.16"
  mkdir -p "$1/host/fxr/10.0.16" "$fx"
  : > "$1/host/fxr/10.0.16/libhostfxr.so"
  for f in libhostpolicy.so libcoreclr.so System.Private.CoreLib.dll System.Runtime.dll libSystem.Native.so; do : > "$fx/$f"; done
  echo '{"runtimeOptions":{"tfm":"net10.0"}}' > "$fx/Microsoft.NETCore.App.runtimeconfig.json"
  cat > "$fx/Microsoft.NETCore.App.deps.json" <<'JSON'
{"runtimeTarget":{"name":".NETCoreApp,Version=v10.0/linux-bionic-arm64"},
 "targets":{".NETCoreApp,Version=v10.0/linux-bionic-arm64":{
  "Microsoft.NETCore.App.Runtime.linux-bionic-arm64/10.0.16":{
   "runtime":{"System.Private.CoreLib.dll":{},"System.Runtime.dll":{}},
   "native":{"libcoreclr.so":{},"libSystem.Native.so":{},"libmonosgen-2.0.a":{}}}}}}
JSON
}

L="$T/good"; make_layout "$L"; expect "complete layout passes (link-time .a assets are not required)" 0 "$L"
L="$T/nodeps"; make_layout "$L"; rm "$L/shared/Microsoft.NETCore.App/10.0.16/Microsoft.NETCore.App.deps.json"
expect "missing Microsoft.NETCore.App.deps.json fails (the reported startup bug)" 1 "$L"
L="$T/norc"; make_layout "$L"; rm "$L/shared/Microsoft.NETCore.App/10.0.16/Microsoft.NETCore.App.runtimeconfig.json"
expect "missing Microsoft.NETCore.App.runtimeconfig.json fails" 1 "$L"
L="$T/noasset"; make_layout "$L"; rm "$L/shared/Microsoft.NETCore.App/10.0.16/System.Runtime.dll"
expect "deps.json asset missing from the folder fails" 1 "$L"
L="$T/nonative"; make_layout "$L"; rm "$L/shared/Microsoft.NETCore.App/10.0.16/libSystem.Native.so"
expect "deps.json native asset missing fails" 1 "$L"
L="$T/rid"; make_layout "$L"; sed -i 's#linux-bionic-arm64#linux-x64#g' "$L/shared/Microsoft.NETCore.App/10.0.16/Microsoft.NETCore.App.deps.json"
expect "deps.json for the wrong RID fails" 1 "$L"
L="$T/nofxr"; make_layout "$L"; rm "$L/host/fxr/10.0.16/libhostfxr.so"
expect "missing libhostfxr.so fails" 1 "$L"
L="$T/mismatch"; make_layout "$L"; mkdir -p "$L/host/fxr/8.0.6"; : > "$L/host/fxr/8.0.6/libhostfxr.so"
expect "hostfxr version without a matching framework fails" 1 "$L"
L="$T/badjson"; make_layout "$L"; echo '{not json' > "$L/shared/Microsoft.NETCore.App/10.0.16/Microsoft.NETCore.App.deps.json"
expect "invalid deps.json fails" 1 "$L"
expect "no argument is a usage error" 2 ""
python3 -I "$CHECK" >/dev/null 2>&1; [ $? = 2 ] && ok "no argument exits 2" || no "no argument exits 2"

# ---- Part 2: host hostfxr reproduction
HOSTROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
CFG="$ROOT/Output/Release/MelonLoader/net8/MelonLoader.runtimeconfig.json"
HOSTDLL="$ROOT/Output/Release/MelonLoader/net8/MelonLoader.NativeHost.dll"
if [ -x "$HOSTROOT/dotnet" ] && [ -f "$HOSTROOT/host/fxr/10.0.16/libhostfxr.so" ] \
   && [ -d "$HOSTROOT/shared/Microsoft.NETCore.App/10.0.16" ] && [ -f "$CFG" ] && [ -f "$HOSTDLL" ]; then
  R="$T/hostroot"; mkdir -p "$R/host/fxr/10.0.16" "$R/shared/Microsoft.NETCore.App"
  cp "$HOSTROOT/dotnet" "$R/"; cp "$HOSTROOT/host/fxr/10.0.16/libhostfxr.so" "$R/host/fxr/10.0.16/"
  cp -r "$HOSTROOT/shared/Microsoft.NETCore.App/10.0.16" "$R/shared/Microsoft.NETCore.App/10.0.16"
  FX="$R/shared/Microsoft.NETCore.App/10.0.16"
  hostrun(){ env -i HOME="$HOME" PATH=/usr/bin DOTNET_ROOT="$R" COREHOST_TRACE=1 COREHOST_TRACE_VERBOSITY=4 \
      "$R/dotnet" exec --runtimeconfig "$CFG" "$HOSTDLL" 2>&1; }
  mv "$FX/Microsoft.NETCore.App.deps.json" "$T/deps.keep"; mv "$FX/Microsoft.NETCore.App.runtimeconfig.json" "$T/rc.keep"
  out="$(hostrun)"; rc=$?
  if [ "$rc" = 150 ] && grep -q "Ignoring FX version \[10.0.16\] without .deps.json" <<<"$out" \
     && grep -q "It was not possible to find any compatible framework version" <<<"$out"; then
    ok "host hostfxr rejects 10.0.16 without deps.json: exit 150 (0x80008096) and 'without .deps.json' in the trace"
  else no "host hostfxr rejects 10.0.16 without deps.json (rc=$rc)"; fi
  mv "$T/deps.keep" "$FX/Microsoft.NETCore.App.deps.json"; mv "$T/rc.keep" "$FX/Microsoft.NETCore.App.runtimeconfig.json"
  out="$(hostrun)"
  if grep -q "found version='10.0.16'" <<<"$out" && grep -q "roll_to_highest_version=1" <<<"$out" \
     && ! grep -q "It was not possible to find any compatible framework version" <<<"$out"; then
    ok "host hostfxr resolves the shipped net8 runtimeconfig (rollForward LatestMajor) to 10.0.16 once deps.json exists"
  else no "host hostfxr resolves the shipped runtimeconfig to 10.0.16"; fi
else
  echo "SKIPPED: host hostfxr reproduction (needs host .NET 10.0.16 under $HOSTROOT and a built MelonLoader net8 output); not counted as passed"
fi

echo "passed=$pass failed=$fail"
[ "$fail" = 0 ]
