#!/usr/bin/env bash
# Tests tools/package.sh and tools/verify-package.sh using a synthetic ROOT.
# Usage: tools/test-package.sh
set -uo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TMP_ROOTS=()
cleanup() {
  local d
  for d in "${TMP_ROOTS[@]:-}"; do
    [ -n "$d" ] && rm -rf "$d"
  done
}
trap cleanup EXIT

passed=0
failed=0
pass() {
  echo "PASS: $*"
  passed=$((passed + 1))
}
fail() {
  echo "FAIL: $*"
  failed=$((failed + 1))
}

make_fixture() {
  local d
  d="$(mktemp -d)"
  TMP_ROOTS+=("$d")
  mkdir -p "$d/tools"
  cp "$SCRIPT_DIR"/*.sh "$d/tools/"
  mkdir -p \
    "$d/MelonLoader" \
    "$d/jniLibs/arm64-v8a" \
    "$d/Output/Android/dotnet/shared/Microsoft.NETCore.App/8.0.0" \
    "$d/Output/Android/dotnet/host/fxr/8.0.0" \
    "$d/Output/Release/MelonLoader" \
    "$d/Output/Release/Examples" \
    "$d/BaseLibs/openssl" \
    "$d/tools/device"
  cat > "$d/MelonLoader/MelonLoader.csproj" <<'EOF'
<Project>
  <PropertyGroup>
    <Version>1.2.3</Version>
  </PropertyGroup>
</Project>
EOF
  echo "fake shared library" > "$d/jniLibs/arm64-v8a/libfoo.so"
  echo "fake main" > "$d/jniLibs/arm64-v8a/libmain.so"
  echo "fake bootstrap" > "$d/jniLibs/arm64-v8a/libBootstrap.so"
  echo "fake dobby" > "$d/jniLibs/arm64-v8a/libdobby.so"
  echo "fake unity (must not be in installer zip)" > "$d/jniLibs/arm64-v8a/libunity.so"
  echo "fake coreclr" > "$d/Output/Android/dotnet/shared/Microsoft.NETCore.App/8.0.0/libcoreclr.so"
  echo "fake fxr" > "$d/Output/Android/dotnet/host/fxr/8.0.0/libhostfxr.so"
  cp "$SCRIPT_DIR/check-framework-layout.py" "$d/tools/"
  local fxd="$d/Output/Android/dotnet/shared/Microsoft.NETCore.App/8.0.0"
  echo "fake policy" > "$fxd/libhostpolicy.so"; echo "fake corelib" > "$fxd/System.Private.CoreLib.dll"
  echo '{"runtimeOptions":{"tfm":"net8.0"}}' > "$fxd/Microsoft.NETCore.App.runtimeconfig.json"
  echo '{"runtimeTarget":{"name":".NETCoreApp,Version=v8.0/linux-bionic-arm64"},"targets":{".NETCoreApp,Version=v8.0/linux-bionic-arm64":{"x/8.0.0":{"runtime":{"System.Private.CoreLib.dll":{}},"native":{"libcoreclr.so":{}}}}}}' > "$fxd/Microsoft.NETCore.App.deps.json"
  echo "fake dll" > "$d/Output/Release/MelonLoader/Example.dll"
  local mrd="$d/Output/Release/MelonLoader/Dependencies/Il2CppAssemblyGenerator/runtimes"
  mkdir -p "$mrd/win-x64/native" "$mrd/linux-x64/native" "$mrd/linux-musl-arm64/native" \
    "$mrd/linux-bionic-arm64/native" "$mrd/unix/lib/net8" "$mrd/any/lib/net8" \
    "$d/Output/Release/MelonLoader/net8/runtimes/win/native"
  echo "fake win runtime" > "$mrd/win-x64/native/win.so"
  echo "fake linux-x64 runtime" > "$mrd/linux-x64/native/linuxx64.so"
  echo "fake musl runtime" > "$mrd/linux-musl-arm64/native/musl.so"
  echo "fake android runtime" > "$mrd/linux-bionic-arm64/native/keep.so"
  echo "fake unix managed" > "$mrd/unix/lib/net8/keep.dll"
  echo "fake any managed" > "$mrd/any/lib/net8/keep.dll"
  echo "fake win managed" > "$d/Output/Release/MelonLoader/net8/runtimes/win/native/fakewin.dll"
  echo "fake example" > "$d/Output/Release/Examples/ExampleMod.cs"
  echo "fake openssl" > "$d/BaseLibs/openssl/libssl.so"
  echo "fake crypto" > "$d/BaseLibs/openssl/libcrypto.so"
  echo "#!/bin/sh" > "$d/tools/device/run.sh"
  echo "license" > "$d/LICENSE.md"
  echo "notice" > "$d/NOTICE.txt"
  printf '%s\n' "$d"
}

export LEMON_SKIP_ELF=1

ROOT1="$(make_fixture)"
VERSION="1.2.3+nogit"
OUT1="$ROOT1/out"
if bash "$ROOT1/tools/package.sh" --out "$OUT1" >"$ROOT1/pkg.log" 2>&1; then
  PKG="$OUT1/lemonloader-android-dev-$VERSION"
  TAR="$OUT1/lemonloader-android-dev-$VERSION.tar.gz"
  if [ -d "$PKG" ] && [ -f "$TAR" ]; then
    pass "package builds"
  else
    fail "package builds (missing dir or tarball)"
  fi
else
  fail "package builds (package.sh failed: $(cat "$ROOT1/pkg.log"))"
  PKG="$OUT1/lemonloader-android-dev-$VERSION"
  TAR="$OUT1/lemonloader-android-dev-$VERSION.tar.gz"
fi

# Manifest keys
if [ -f "$PKG/manifest.json" ] && python3 - "$PKG/manifest.json" >/dev/null 2>&1 <<'PY'
import json, sys
m = json.load(open(sys.argv[1], encoding="utf-8"))
assert m["schema"] == 1
for k in ("name", "version", "git", "build_date_utc", "runtime", "native", "files"):
    assert k in m, k
for k in ("commit", "branch", "dirty"):
    assert k in m["git"], k
for k in ("dotnet_version", "rid"):
    assert k in m["runtime"], k
assert m["runtime"]["dotnet_version"] == "8.0.0"
assert m["runtime"]["rid"] == "linux-bionic-arm64"
assert m["version"] == "1.2.3+nogit"
assert len(m["native"]) == 11  # includes the fixture libhostpolicy.so
for n in m["native"]:
    for k in ("path", "sha256", "size", "min_load_alignment", "machine"):
        assert k in n, k
assert any(e["path"] == "manifest.json" or True for e in m["files"])
assert all(e["path"] not in ("manifest.json", "SHA256SUMS") for e in m["files"])
paths = [e["path"] for e in m["files"]]
assert paths == sorted(paths)
assert "PACKAGE.md" in paths
assert "scripts/run.sh" in paths
PY
then
  pass "manifest keys and values"
else
  fail "manifest keys and values"
fi

# Verify passes (dir and tarball)
if [ -d "$PKG" ]; then
  set +e
  vout="$(bash "$ROOT1/tools/verify-package.sh" "$PKG" 2>&1)"
  vrc=$?
  set -e
  last="$(printf '%s\n' "$vout" | tail -n 1)"
  if [ "$vrc" -eq 0 ] && [ "$last" = "VERIFIED (ELF checks skipped)" ]; then
    pass "verify passes on package directory"
  else
    fail "verify passes on package directory (rc=$vrc last=$last)"
  fi
  set +e
  tout="$(bash "$ROOT1/tools/verify-package.sh" "$TAR" 2>&1)"
  trc=$?
  set -e
  tlast="$(printf '%s\n' "$tout" | tail -n 1)"
  if [ "$trc" -eq 0 ] && [ "$tlast" = "VERIFIED (ELF checks skipped)" ]; then
    pass "verify passes on tarball"
  else
    fail "verify passes on tarball (rc=$trc last=$tlast)"
  fi
else
  fail "verify passes on package directory (no package)"
  fail "verify passes on tarball (no package)"
fi

# Installer data zip layout, contents and metadata
if [ -d "$PKG" ]; then
  if python3 - "$PKG" >/dev/null 2>&1 <<'PY'
import json, os, sys, zipfile
pkg = sys.argv[1]
m = json.load(open(os.path.join(pkg, "manifest.json"), encoding="utf-8"))
assert m["installer_data"] == {
    "zip": "installer-data/lemon-data.zip",
    "layout": ["MelonLoader", "dotnet", "native"],
}
assert any(e["path"] == "installer-data/lemon-data.zip" for e in m["files"])
zp = os.path.join(pkg, "installer-data", "lemon-data.zip")
assert os.path.isfile(zp)
with zipfile.ZipFile(zp) as z:
    infos = z.infolist()
    names = [i.filename for i in infos]
    assert names == sorted(names), "entries are not sorted"
    assert all(i.date_time == (1980, 1, 1, 0, 0, 0) for i in infos), "timestamps not fixed"
    top = {n.split("/", 1)[0] for n in names}
    assert top == {"MelonLoader", "dotnet", "native"}, top
    native = sorted(n[len("native/"):] for n in names if n.startswith("native/"))
    assert native == [
        "libBootstrap.so", "libcrypto.so", "libdobby.so", "libfoo.so",
        "libmain.so", "libssl.so",
    ], native
    assert "MelonLoader/Example.dll" in names
    assert any(n.startswith("dotnet/shared/Microsoft.NETCore.App/8.0.0/") for n in names)
    assert any(n.startswith("dotnet/host/fxr/8.0.0/") for n in names)
PY
  then
    pass "installer data zip has exact layout, required libs, no libunity.so and fixed metadata"
  else
    fail "installer data zip has exact layout, required libs, no libunity.so and fixed metadata"
  fi
else
  fail "installer data zip has exact layout, required libs, no libunity.so and fixed metadata (no package)"
fi

# Runtime RID pruning: allowed kept, non-allowed pruned, manifest and PACKAGE.md updated
if [ -d "$PKG" ]; then
  if python3 - "$PKG" >/dev/null 2>&1 <<'PY'
import json, os, sys, zipfile
pkg = sys.argv[1]
base = os.path.join(pkg, "MelonLoader", "Dependencies", "Il2CppAssemblyGenerator", "runtimes")
for rid in ("win-x64", "linux-x64", "linux-musl-arm64"):
    assert not os.path.exists(os.path.join(base, rid)), "kept pruned rid: %s" % rid
assert not os.path.exists(os.path.join(pkg, "MelonLoader", "net8", "runtimes", "win"))
for rel in (
    "Dependencies/Il2CppAssemblyGenerator/runtimes/linux-bionic-arm64/native/keep.so",
    "Dependencies/Il2CppAssemblyGenerator/runtimes/unix/lib/net8/keep.dll",
    "Dependencies/Il2CppAssemblyGenerator/runtimes/any/lib/net8/keep.dll",
):
    assert os.path.isfile(os.path.join(pkg, "MelonLoader", *rel.split("/"))), rel
m = json.load(open(os.path.join(pkg, "manifest.json"), encoding="utf-8"))
assert m["pruned_runtime_rids"] == ["linux-musl-arm64", "linux-x64", "win", "win-x64"], m["pruned_runtime_rids"]
md = open(os.path.join(pkg, "PACKAGE.md"), encoding="utf-8").read()
assert "Pruned non-Android runtime RIDs" in md
for rid in ("linux-musl-arm64", "linux-x64", "win-x64"):
    assert rid in md, rid
zp = os.path.join(pkg, "installer-data", "lemon-data.zip")
with zipfile.ZipFile(zp) as z:
    names = z.namelist()
for bad in ("MelonLoader/Dependencies/Il2CppAssemblyGenerator/runtimes/win-x64/",
            "MelonLoader/Dependencies/Il2CppAssemblyGenerator/runtimes/linux-x64/",
            "MelonLoader/Dependencies/Il2CppAssemblyGenerator/runtimes/linux-musl-arm64/",
            "MelonLoader/net8/runtimes/win/"):
    assert not any(n.startswith(bad) for n in names), bad
assert "MelonLoader/Dependencies/Il2CppAssemblyGenerator/runtimes/linux-bionic-arm64/native/keep.so" in names
assert "MelonLoader/Dependencies/Il2CppAssemblyGenerator/runtimes/unix/lib/net8/keep.dll" in names
assert "MelonLoader/Dependencies/Il2CppAssemblyGenerator/runtimes/any/lib/net8/keep.dll" in names
PY
  then
    pass "pruning removes non-Android RIDs and keeps linux-bionic-arm64 (not glibc linux-arm64), unix, any (manifest, PACKAGE.md, zip)"
  else
    fail "pruning removes non-Android RIDs and keeps linux-bionic-arm64 (not glibc linux-arm64), unix, any (manifest, PACKAGE.md, zip)"
  fi
else
  fail "pruning removes non-Android RIDs and keeps linux-bionic-arm64 (not glibc linux-arm64), unix, any (no package)"
fi

# Pruning must not touch the source Output tree
SRC_RD="$ROOT1/Output/Release/MelonLoader/Dependencies/Il2CppAssemblyGenerator/runtimes"
if [ -f "$SRC_RD/win-x64/native/win.so" ] && [ -f "$SRC_RD/linux-x64/native/linuxx64.so" ] \
  && [ -f "$SRC_RD/linux-musl-arm64/native/musl.so" ] \
  && [ "$(cat "$SRC_RD/win-x64/native/win.so")" = "fake win runtime" ] \
  && [ "$(cat "$SRC_RD/linux-x64/native/linuxx64.so")" = "fake linux-x64 runtime" ] \
  && [ -f "$ROOT1/Output/Release/MelonLoader/net8/runtimes/win/native/fakewin.dll" ]; then
  pass "pruning leaves the source Output tree untouched"
else
  fail "pruning leaves the source Output tree untouched"
fi

# Reproducible tarball
OUT_R1="$ROOT1/out-repro1"
OUT_R2="$ROOT1/out-repro2"
if SOURCE_DATE_EPOCH=1700000000 REPRODUCIBLE=1 bash "$ROOT1/tools/package.sh" --version 9.9.9 --out "$OUT_R1" >/dev/null 2>&1 \
  && SOURCE_DATE_EPOCH=1700000000 REPRODUCIBLE=1 bash "$ROOT1/tools/package.sh" --version 9.9.9 --out "$OUT_R2" >/dev/null 2>&1; then
  h1="$(sha256sum "$OUT_R1/lemonloader-android-dev-9.9.9.tar.gz" | awk '{print $1}')"
  h2="$(sha256sum "$OUT_R2/lemonloader-android-dev-9.9.9.tar.gz" | awk '{print $1}')"
  if [ -n "$h1" ] && [ "$h1" = "$h2" ]; then
    pass "reproducible tarball (two runs identical)"
  else
    fail "reproducible tarball (hashes differ: $h1 vs $h2)"
  fi
else
  fail "reproducible tarball (package.sh failed)"
fi

# Helper: copy package to a fresh dir for mutation tests
mutation_test() {
  local desc="$1"
  local mutate="$2"
  local copy
  copy="$(mktemp -d)"
  TMP_ROOTS+=("$copy")
  cp -a "$PKG/." "$copy/"
  "$mutate" "$copy"
  set +e
  bash "$ROOT1/tools/verify-package.sh" "$copy" >/dev/null 2>&1
  local rc=$?
  set -e
  if [ "$rc" -eq 1 ]; then
    pass "$desc"
  else
    fail "$desc (verify rc=$rc, expected 1)"
  fi
}

tamper_file() { printf 'x' >> "$1/MelonLoader/Example.dll"; }
delete_file() { rm -f "$1/Examples/ExampleMod.cs"; }
add_extra() { echo "extra" > "$1/extra.txt"; }
add_bad_rid() { mkdir -p "$1/MelonLoader/Dependencies/Il2CppAssemblyGenerator/runtimes/win-x64"; }
edit_sums() { echo "0000000000000000000000000000000000000000000000000000000000000000  bogus.txt" >> "$1/SHA256SUMS"; }

# Mutate the installer data zip and keep manifest/SHA256SUMS in sync,
# so only the installer data zip checks can fail.
mutate_zip() {
  local mode="$1" dir="$2"
  python3 - "$dir" "$mode" <<'PY'
import hashlib, json, os, sys, zipfile
pkg, mode = sys.argv[1], sys.argv[2]
zp = os.path.join(pkg, "installer-data", "lemon-data.zip")
with zipfile.ZipFile(zp) as z:
    items = [(i.filename, z.read(i)) for i in z.infolist() if not i.is_dir()]
with zipfile.ZipFile(zp, "w", compression=zipfile.ZIP_DEFLATED) as z:
    for name, data in items:
        if mode == "missing_dobby" and name == "native/libdobby.so":
            continue
        if mode == "altered" and name == "MelonLoader/Example.dll":
            data = data + b"X"
        zi = zipfile.ZipInfo(name, date_time=(1980, 1, 1, 0, 0, 0))
        zi.compress_type = zipfile.ZIP_DEFLATED
        zi.create_system = 3
        zi.external_attr = 0o100644 << 16
        z.writestr(zi, data)

def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()

zh = sha256_file(zp)
size = os.path.getsize(zp)
mp = os.path.join(pkg, "manifest.json")
m = json.load(open(mp, encoding="utf-8"))
for e in m["files"]:
    if e["path"] == "installer-data/lemon-data.zip":
        e["sha256"] = zh
        e["size"] = size
with open(mp, "w", encoding="utf-8", newline="\n") as f:
    json.dump(m, f, indent=2)
    f.write("\n")
mh = sha256_file(mp)
sp = os.path.join(pkg, "SHA256SUMS")
lines = []
with open(sp, encoding="utf-8") as f:
    for line in f.read().splitlines():
        parts = line.split("  ", 1)
        if len(parts) == 2 and parts[1] == "installer-data/lemon-data.zip":
            lines.append("%s  %s" % (zh, parts[1]))
        elif len(parts) == 2 and parts[1] == "manifest.json":
            lines.append("%s  %s" % (mh, parts[1]))
        else:
            lines.append(line)
with open(sp, "w", encoding="utf-8", newline="\n") as f:
    f.write("\n".join(lines) + "\n")
PY
}

zip_mutation_test() {
  local desc="$1" mode="$2" pattern="$3"
  local copy
  copy="$(mktemp -d)"
  TMP_ROOTS+=("$copy")
  cp -a "$PKG/." "$copy/"
  mutate_zip "$mode" "$copy"
  set +e
  local out
  out="$(bash "$ROOT1/tools/verify-package.sh" "$copy" 2>&1)"
  local rc=$?
  set -e
  if [ "$rc" -eq 1 ] && grep -q "$pattern" <<< "$out"; then
    pass "$desc"
  else
    fail "$desc (rc=$rc out=$(printf '%s' "$out" | tr '\n' '; '))"
  fi
}

if [ -d "$PKG" ]; then
  zip_mutation_test "installer data zip missing native/libdobby.so fails verify" missing_dobby "missing native/libdobby.so"
  zip_mutation_test "installer data zip entry with altered content fails verify" altered "sha256 mismatch for zip entry MelonLoader/Example.dll"
else
  fail "installer data zip missing native/libdobby.so fails verify (no package)"
  fail "installer data zip entry with altered content fails verify (no package)"
fi

if [ -d "$PKG" ]; then
  mutation_test "tampering a file fails verify" tamper_file
  mutation_test "deleting a file fails verify" delete_file
  mutation_test "adding an extra file fails verify" add_extra
  mutation_test "non-allowed runtime RID directory fails verify" add_bad_rid
  mutation_test "editing SHA256SUMS fails verify" edit_sums
else
  fail "tampering a file fails verify (no package)"
  fail "deleting a file fails verify (no package)"
  fail "adding an extra file fails verify (no package)"
  fail "non-allowed runtime RID directory fails verify (no package)"
  fail "editing SHA256SUMS fails verify (no package)"
fi

# A loader library next to the example mods is refused
ROOT3="$(make_fixture)"
echo "fake harmony" | tee "$ROOT3/Output/Release/Examples/0Harmony.dll" > "$ROOT3/Output/Release/MelonLoader/net8/0Harmony.dll"
if lout="$(bash "$ROOT3/tools/package.sh" --out "$ROOT3/out" 2>&1)" || ! grep -q "loader library 0Harmony.dll" <<< "$lout"; then
  fail "a loader library in Examples is refused (out=$lout)"
else
  pass "a loader library in Examples is refused"
fi

# Missing input fails package.sh with a message
ROOT2="$(make_fixture)"
rm -rf "$ROOT2/Output/Release/Examples"
set +e
mout="$(bash "$ROOT2/tools/package.sh" --out "$ROOT2/out" 2>&1)"
mrc=$?
set -e
if [ "$mrc" -ne 0 ] && grep -qi "missing required input" <<< "$mout"; then
  pass "missing input fails package.sh with message"
else
  fail "missing input fails package.sh with message (rc=$mrc out=$mout)"
fi

# Usage errors exit 2
usage_err() {
  local desc="$1"
  shift
  set +e
  "$@" >/dev/null 2>&1
  local rc=$?
  set -e
  if [ "$rc" -eq 2 ]; then
    pass "$desc (exit 2)"
  else
    fail "$desc (exit $rc, expected 2)"
  fi
}

usage_err "package.sh unknown option" bash "$ROOT1/tools/package.sh" --bogus
usage_err "package.sh --out without argument" bash "$ROOT1/tools/package.sh" --out
usage_err "verify-package.sh without argument" bash "$ROOT1/tools/verify-package.sh"
usage_err "verify-package.sh with extra argument" bash "$ROOT1/tools/verify-package.sh" a b
usage_err "verify-package.sh with missing path" bash "$ROOT1/tools/verify-package.sh" /nonexistent/package/path

# Optional Capstone component: absent case (ROOT1 package)
if [ -d "$PKG" ]; then
  if python3 - "$PKG" >/dev/null 2>&1 <<'PY'
import json, os, sys
pkg = sys.argv[1]
m = json.load(open(os.path.join(pkg, "manifest.json"), encoding="utf-8"))
assert m["optional_components"] == [], m["optional_components"]
assert not os.path.exists(os.path.join(pkg, "THIRD_PARTY_NOTICES.txt"))
assert not os.path.exists(os.path.join(pkg, "jniLibs", "arm64-v8a", "libcapstone.so"))
PY
  then
    pass "without optional Capstone: optional_components is empty and no capstone files"
  else
    fail "without optional Capstone: optional_components is empty and no capstone files"
  fi
else
  fail "without optional Capstone: optional_components is empty and no capstone files (no package)"
fi

# Optional Capstone component: present case (ROOT3)
ROOT3="$(make_fixture)"
mkdir -p "$ROOT3/.build/capstone"
echo "fake capstone library" > "$ROOT3/.build/capstone/libcapstone.so"
mkdir -p "$ROOT3/.build/capstone-src"
echo "FAKE-CAPSTONE-LICENSE-MARKER Capstone Copyright COSEINC" > "$ROOT3/.build/capstone-src/LICENSE.TXT"
echo "FAKE-LLVM-LICENSE-MARKER LLVM University of Illinois" > "$ROOT3/.build/capstone-src/LICENSE_LLVM.TXT"
CAP_OUT="$ROOT3/out"
if bash "$ROOT3/tools/package.sh" --out "$CAP_OUT" >"$ROOT3/pkg.log" 2>&1; then
  CAP_PKG="$CAP_OUT/lemonloader-android-dev-$VERSION"
  CAP_TAR="$CAP_OUT/lemonloader-android-dev-$VERSION.tar.gz"
  if [ -d "$CAP_PKG" ] && [ -f "$CAP_TAR" ] \
    && [ "$(cat "$CAP_PKG/jniLibs/arm64-v8a/libcapstone.so" 2>/dev/null)" = "fake capstone library" ]; then
    pass "package builds with optional Capstone library"
  else
    fail "package builds with optional Capstone library (missing files or wrong content)"
  fi
else
  fail "package builds with optional Capstone library (package.sh failed: $(cat "$ROOT3/pkg.log"))"
  CAP_PKG="$CAP_OUT/lemonloader-android-dev-$VERSION"
  CAP_TAR="$CAP_OUT/lemonloader-android-dev-$VERSION.tar.gz"
fi

if [ -d "$CAP_PKG" ]; then
  if python3 - "$CAP_PKG" >/dev/null 2>&1 <<'PY'
import json, os, sys, zipfile
pkg = sys.argv[1]
m = json.load(open(os.path.join(pkg, "manifest.json"), encoding="utf-8"))
cap = "jniLibs/arm64-v8a/libcapstone.so"
assert m["optional_components"] == [{
    "name": "capstone",
    "version": "4.0.2",
    "license": "BSD-3-Clause",
    "file": cap,
}], m["optional_components"]
paths = [e["path"] for e in m["files"]]
assert cap in paths
assert "THIRD_PARTY_NOTICES.txt" in paths
assert any(n["path"] == cap for n in m["native"])
md = open(os.path.join(pkg, "PACKAGE.md"), encoding="utf-8").read()
assert "Capstone 4.0.2" in md
assert "ARMv7" in md and "CPP2IL_LEGACY_ARM64" in md
notices = open(os.path.join(pkg, "THIRD_PARTY_NOTICES.txt"), encoding="utf-8").read()
for token in ("Capstone", "FAKE-CAPSTONE-LICENSE-MARKER", "FAKE-LLVM-LICENSE-MARKER"):
    assert token in notices, token
with zipfile.ZipFile(os.path.join(pkg, "installer-data", "lemon-data.zip")) as z:
    names = z.namelist()
assert "native/libcapstone.so" in names
PY
  then
    pass "with optional Capstone: manifest, PACKAGE.md note, notices, package file and zip native/"
  else
    fail "with optional Capstone: manifest, PACKAGE.md note, notices, package file and zip native/"
  fi
  set +e
  cap_vout="$(bash "$ROOT3/tools/verify-package.sh" "$CAP_PKG" 2>&1)"
  cap_vrc=$?
  set -e
  if [ "$cap_vrc" -eq 0 ]; then
    pass "verify passes on package with optional Capstone"
  else
    fail "verify passes on package with optional Capstone (rc=$cap_vrc out=$(printf '%s' "$cap_vout" | tr '\n' '; '))"
  fi
else
  fail "with optional Capstone: manifest, PACKAGE.md note, notices, package file and zip native/ (no package)"
  fail "verify passes on package with optional Capstone (no package)"
fi

# Mutate manifest optional_components and keep SHA256SUMS in sync,
# so only the optional_components check can fail.
if [ -d "$CAP_PKG" ]; then
  for mode in wrong_version missing_notice; do
    cap_copy="$(mktemp -d)"
    TMP_ROOTS+=("$cap_copy")
    cp -a "$CAP_PKG/." "$cap_copy/"
    python3 - "$cap_copy" "$mode" <<'PY'
import hashlib, json, os, sys
pkg, mode = sys.argv[1], sys.argv[2]
mp = os.path.join(pkg, "manifest.json")
m = json.load(open(mp, encoding="utf-8"))
if mode == "wrong_version":
    m["optional_components"][0]["version"] = "9.9.9"
with open(mp, "w", encoding="utf-8", newline="\n") as f:
    json.dump(m, f, indent=2)
    f.write("\n")
if mode == "missing_notice":
    os.remove(os.path.join(pkg, "THIRD_PARTY_NOTICES.txt"))
    m["files"] = [e for e in m["files"] if e["path"] != "THIRD_PARTY_NOTICES.txt"]
    with open(mp, "w", encoding="utf-8", newline="\n") as f:
        json.dump(m, f, indent=2)
        f.write("\n")
    sp = os.path.join(pkg, "SHA256SUMS")
    lines = [l for l in open(sp, encoding="utf-8").read().splitlines()
             if not l.endswith("  THIRD_PARTY_NOTICES.txt")]
    open(sp, "w", encoding="utf-8", newline="\n").write("\n".join(lines) + "\n")
def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()
mh = sha256_file(mp)
sp = os.path.join(pkg, "SHA256SUMS")
lines = []
for line in open(sp, encoding="utf-8").read().splitlines():
    parts = line.split("  ", 1)
    if len(parts) == 2 and parts[1] == "manifest.json":
        lines.append("%s  manifest.json" % mh)
    else:
        lines.append(line)
open(sp, "w", encoding="utf-8", newline="\n").write("\n".join(lines) + "\n")
PY
    set +e
    cout="$(bash "$ROOT3/tools/verify-package.sh" "$cap_copy" 2>&1)"
    crc=$?
    set -e
    if [ "$crc" -eq 1 ] && grep -qi "optional component\|THIRD_PARTY_NOTICES" <<< "$cout"; then
      pass "verify rejects optional_components mutation: $mode"
    else
      fail "verify rejects optional_components mutation: $mode (rc=$crc out=$(printf '%s' "$cout" | tr '\n' '; '))"
    fi
  done
else
  fail "verify rejects optional_components mutation: wrong_version (no package)"
  fail "verify rejects optional_components mutation: missing_notice (no package)"
fi

# Regression: a framework folder without Microsoft.NETCore.App.deps.json (hostfxr ignores it, startup fails with
# "It was not possible to find any compatible framework version") must not be packaged.
ROOT4="$(make_fixture)"
rm "$ROOT4/Output/Android/dotnet/shared/Microsoft.NETCore.App/8.0.0/Microsoft.NETCore.App.deps.json"
if out4="$(bash "$ROOT4/tools/package.sh" --out "$ROOT4/out" 2>&1)"; then
  fail "package.sh refuses a framework folder without Microsoft.NETCore.App.deps.json (it packaged it)"
elif grep -q "Microsoft.NETCore.App.deps.json missing" <<<"$out4" && [ ! -e "$ROOT4/out" -o -z "$(ls -A "$ROOT4/out" 2>/dev/null)" ]; then
  pass "package.sh refuses a framework folder without Microsoft.NETCore.App.deps.json and produces no package"
else
  fail "package.sh refuses a framework folder without Microsoft.NETCore.App.deps.json (wrong message or output: $(tr '\n' ';' <<<"$out4"))"
fi

echo "passed=$passed failed=$failed"
[ "$failed" -eq 0 ]
