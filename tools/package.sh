#!/usr/bin/env bash
# Builds a portable Android developer test package from existing build outputs.
# Usage: tools/package.sh [--out DIR] [--version V]
#   --out DIR      output directory (default: ROOT/Output/Package)
#   --version V    package version (default: csproj <Version> + short git sha)
# Env: SOURCE_DATE_EPOCH (build date / tarball mtime), REPRODUCIBLE=1 (fixed mtime,
#      default 0 if SOURCE_DATE_EPOCH is unset), LEMON_SKIP_ELF=1 (skip ELF check)
# Exit: 0 ok, 1 missing input or build error, 2 usage error.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
NAME_BASE="lemonloader-android-dev"

usage() {
  echo "Usage: tools/package.sh [--out DIR] [--version V]" >&2
  exit 2
}

OUT_DIR=""
VERSION_OPT=""
while [ $# -gt 0 ]; do
  case "$1" in
    --out)
      [ $# -ge 2 ] || usage
      OUT_DIR="$2"
      shift 2
      ;;
    --out=*)
      OUT_DIR="${1#--out=}"
      shift
      ;;
    --version)
      [ $# -ge 2 ] || usage
      VERSION_OPT="$2"
      shift 2
      ;;
    --version=*)
      VERSION_OPT="${1#--version=}"
      shift
      ;;
    -h|--help)
      usage
      ;;
    *)
      echo "package.sh: unknown option: $1" >&2
      usage
      ;;
  esac
done

die() {
  echo "package.sh: $*" >&2
  exit 1
}

# Required inputs
for d in \
  "$ROOT/jniLibs/arm64-v8a" \
  "$ROOT/Output/Android/dotnet" \
  "$ROOT/Output/Release/MelonLoader" \
  "$ROOT/Output/Release/Examples" \
  "$ROOT/BaseLibs/openssl"
do
  [ -d "$d" ] || die "missing required input directory: $d"
done

shopt -s nullglob
jni_so=("$ROOT"/jniLibs/arm64-v8a/*.so)
[ "${#jni_so[@]}" -gt 0 ] || die "missing required input: no .so files in $ROOT/jniLibs/arm64-v8a"
ssl_so=("$ROOT"/BaseLibs/openssl/*.so)
[ "${#ssl_so[@]}" -gt 0 ] || die "missing required input: no .so files in $ROOT/BaseLibs/openssl"
shopt -u nullglob
for lib in libmain.so libBootstrap.so libdobby.so; do
  [ -f "$ROOT/jniLibs/arm64-v8a/$lib" ] || die "missing required input: $ROOT/jniLibs/arm64-v8a/$lib"
done

# Derived dotnet runtime version: exactly one dir under dotnet/shared/Microsoft.NETCore.App
shopt -s nullglob
rt_dirs=("$ROOT"/Output/Android/dotnet/shared/Microsoft.NETCore.App/*/)
shopt -u nullglob
[ "${#rt_dirs[@]}" -eq 1 ] || die "expected exactly one runtime directory under $ROOT/Output/Android/dotnet/shared/Microsoft.NETCore.App, found ${#rt_dirs[@]}"
DOTNET_VERSION="$(basename "${rt_dirs[0]%/}")"
python3 -I "$ROOT/tools/check-framework-layout.py" "$ROOT/Output/Android/dotnet" >&2 || die "Output/Android/dotnet is not a complete framework layout (rerun tools/build-runtime.sh)"

# Git info
GIT_COMMIT=""
GIT_BRANCH=""
GIT_DIRTY="false"
if GIT_COMMIT="$(git -C "$ROOT" rev-parse --short HEAD 2>/dev/null)"; then
  GIT_BRANCH="$(git -C "$ROOT" rev-parse --abbrev-ref HEAD 2>/dev/null || true)"
  # Submodules are judged separately: one whose only changes are exactly External/patches/<name>/*.patch is clean.
  if [ -n "$(git -C "$ROOT" status --porcelain --ignore-submodules=dirty 2>/dev/null || true)" ]; then
    GIT_DIRTY="true"
  fi
  for sub in "$ROOT"/External/*/; do
    sub="${sub%/}"; name="$(basename "$sub")"
    [ -e "$sub/.git" ] || continue
    [ -z "$(git -C "$sub" status --porcelain 2>/dev/null || true)" ] && continue
    if [ -d "$ROOT/External/patches/$name" ] && [ -z "$(git -C "$sub" status --porcelain | grep -v '^ M ' || true)" ] \
       && cmp -s <(git -C "$sub" diff) <(cat "$ROOT/External/patches/$name"/*.patch); then
      continue
    fi
    GIT_DIRTY="true"
  done
else
  GIT_COMMIT=""
  GIT_BRANCH=""
  GIT_DIRTY="false"
fi

# Version
if [ -z "$VERSION_OPT" ]; then
  CSPROJ="$ROOT/MelonLoader/MelonLoader.csproj"
  [ -f "$CSPROJ" ] || die "missing required input: $CSPROJ"
  base="$(python3 - "$CSPROJ" <<'PY'
import re, sys
text = open(sys.argv[1], encoding="utf-8").read()
m = re.search(r"<Version>\s*([^<]+?)\s*</Version>", text)
print(m.group(1) if m else "")
PY
)"
  [ -n "$base" ] || die "no <Version> element in $CSPROJ"
  if [ -n "$GIT_COMMIT" ]; then
    VERSION="${base}+${GIT_COMMIT}"
    [ "$GIT_DIRTY" = "true" ] && VERSION="${VERSION}+dirty"
  else
    VERSION="${base}+nogit"
  fi
else
  VERSION="$VERSION_OPT"
fi

[ -n "$OUT_DIR" ] || OUT_DIR="$ROOT/Output/Package"
mkdir -p "$OUT_DIR"
OUT_DIR="$(cd "$OUT_DIR" && pwd)"
NAME="${NAME_BASE}-${VERSION}"
PKG="$OUT_DIR/$NAME"
TAR="$OUT_DIR/$NAME.tar.gz"

rm -rf "$PKG"
rm -f "$TAR"
mkdir -p "$PKG"

# Copy inputs
mkdir -p "$PKG/jniLibs/arm64-v8a"
cp -a "$ROOT"/jniLibs/arm64-v8a/*.so "$PKG/jniLibs/arm64-v8a/"

# Optional Capstone library (built by tools/build-capstone.sh)
HAS_CAPSTONE=0
if [ -f "$ROOT/.build/capstone/libcapstone.so" ]; then
  HAS_CAPSTONE=1
  cp -a "$ROOT/.build/capstone/libcapstone.so" "$PKG/jniLibs/arm64-v8a/libcapstone.so"
  # Ship Capstone's own licence files verbatim (never a retyped copy).
  CSRC="$ROOT/.build/capstone-src"
  if [ ! -f "$CSRC/LICENSE.TXT" ] || [ ! -f "$CSRC/LICENSE_LLVM.TXT" ]; then
    echo "package.sh: Capstone licence files not found in $CSRC (rebuild with tools/build-capstone.sh)" >&2
    exit 1
  fi
  {
    echo "THIRD PARTY NOTICES"
    echo "==================="
    echo
    echo "This package includes the optional Capstone 4.0.2 library (jniLibs/arm64-v8a/libcapstone.so, and"
    echo "native/libcapstone.so in installer-data/lemon-data.zip). It is needed only for ARMv7 or"
    echo "CPP2IL_LEGACY_ARM64; the default ARM64 path does not need it."
    echo "Source: https://github.com/capstone-engine/capstone (tag 4.0.2). Licence files follow verbatim."
    echo
    echo "----- Capstone LICENSE.TXT -----"
    cat "$CSRC/LICENSE.TXT"
    echo
    echo "----- Capstone LICENSE_LLVM.TXT -----"
    cat "$CSRC/LICENSE_LLVM.TXT"
  } > "$PKG/THIRD_PARTY_NOTICES.txt"
fi

cp -a "$ROOT/Output/Android/dotnet" "$PKG/dotnet"
cp -a "$ROOT/Output/Release/MelonLoader" "$PKG/MelonLoader"
cp -a "$ROOT/Output/Release/Examples" "$PKG/Examples"
# A second copy of a loader library in Mods/ could be loaded instead of the loader's own.
for f in "$PKG"/Examples/*.dll; do
  if [ -e "$PKG/MelonLoader/net8/$(basename "$f")" ]; then
    echo "ERROR: Examples contains the loader library $(basename "$f")" >&2; rm -rf "$PKG"; exit 1
  fi
done
mkdir -p "$PKG/BaseLibs/openssl"
cp -a "$ROOT"/BaseLibs/openssl/*.so "$PKG/BaseLibs/openssl/"
if [ -d "$ROOT/tools/device" ]; then
  cp -a "$ROOT/tools/device" "$PKG/scripts"
fi
for f in LICENSE.md NOTICE.txt; do
  if [ -f "$ROOT/$f" ]; then
    cp -a "$ROOT/$f" "$PKG/$f"
  fi
done

TMP_PRUNED="$(mktemp)"
TMP_ELF="$(mktemp)"
trap 'rm -f "$TMP_ELF" "$TMP_PRUNED"' EXIT

# Prune non-Android runtime RID folders on the package copy (never the source tree).
python3 - "$PKG/MelonLoader" "$TMP_PRUNED" <<'PY'
import os
import shutil
import sys

root, out = sys.argv[1], sys.argv[2]
allowed = {"linux-bionic-arm64", "linux", "unix", "any"}
pruned = set()
for dirpath, dirnames, filenames in os.walk(root, topdown=True):
    if os.path.basename(dirpath) != "runtimes":
        continue
    for d in list(dirnames):
        if d in allowed:
            continue
        full = os.path.join(dirpath, d)
        if os.path.islink(full):
            os.unlink(full)
        else:
            shutil.rmtree(full)
        dirnames.remove(d)
        pruned.add(d)
with open(out, "w", encoding="utf-8") as f:
    for r in sorted(pruned):
        f.write(r + "\n")
PY

# Installer data zip: MelonLoader/, dotnet/, native/ (reproducible, sorted entries)
python3 - "$PKG" <<'PY'
import os
import sys
import zipfile

pkg = sys.argv[1]
out = os.path.join(pkg, "installer-data", "lemon-data.zip")
os.makedirs(os.path.dirname(out), exist_ok=True)

entries = []

def add_tree(src_root, prefix):
    for dirpath, dirnames, filenames in os.walk(src_root):
        dirnames.sort()
        for fn in sorted(filenames):
            p = os.path.join(dirpath, fn)
            if not os.path.isfile(p):
                continue
            rel = os.path.relpath(p, src_root).replace(os.sep, "/")
            entries.append((prefix + "/" + rel, p))

add_tree(os.path.join(pkg, "MelonLoader"), "MelonLoader")
add_tree(os.path.join(pkg, "dotnet"), "dotnet")
for d in (os.path.join(pkg, "jniLibs", "arm64-v8a"), os.path.join(pkg, "BaseLibs", "openssl")):
    for fn in sorted(os.listdir(d)):
        if not fn.endswith(".so") or fn == "libunity.so":
            continue
        p = os.path.join(d, fn)
        if os.path.isfile(p):
            entries.append(("native/" + fn, p))

entries.sort(key=lambda x: x[0])
names = [n for n, _ in entries]
if len(names) != len(set(names)):
    sys.exit("package.sh: duplicate entry in installer data zip")

fixed = (1980, 1, 1, 0, 0, 0)
with zipfile.ZipFile(out, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
    for name, p in entries:
        zi = zipfile.ZipInfo(name, date_time=fixed)
        zi.compress_type = zipfile.ZIP_DEFLATED
        zi.create_system = 3
        zi.external_attr = 0o100644 << 16
        with open(p, "rb") as f:
            zf.writestr(zi, f.read())
PY

# ELF check (unless skipped)
SKIP_ELF="${LEMON_SKIP_ELF:-0}"
mapfile -t sos < <(find "$PKG" -type f -name '*.so' | LC_ALL=C sort)
if [ "$SKIP_ELF" != "1" ]; then
  [ "${#sos[@]}" -gt 0 ] || die "no .so files found in package"
  if ! elf_out="$(bash "$ROOT/tools/verify-android-elf.sh" "${sos[@]}" 2>&1)"; then
    echo "$elf_out" >&2
    die "ELF check failed for packaged shared libraries"
  fi
  printf '%s\n' "$elf_out" > "$TMP_ELF"
fi

# PACKAGE.md
if [ -f "$PKG/scripts/device-test-report.md" ] || [ -f "$PKG/scripts/device-test-report.txt" ] || [ -f "$PKG/DEVICE_TEST_REPORT.md" ]; then
  test_status="A device test report is included in this package."
else
  test_status="Runtime testing on a device is PENDING (no device test report is included)."
fi

PRUNED_PRETTY="$(awk 'BEGIN { ORS = "" } { if (NR > 1) printf ", "; print }' "$TMP_PRUNED")"
[ -n "$PRUNED_PRETTY" ] || PRUNED_PRETTY="none"

cat > "$PKG/PACKAGE.md" <<EOF
# LemonLoader Android developer test package

Name: ${NAME_BASE}
Version: ${VERSION}
Runtime: .NET ${DOTNET_VERSION} (linux-bionic-arm64)

## Layout

- \`jniLibs/arm64-v8a/\` - Android arm64 native libraries
- \`dotnet/\` - .NET Android runtime tree
- \`MelonLoader/\` - MelonLoader assemblies and files
- \`Examples/\` - example mods
- \`BaseLibs/openssl/\` - OpenSSL shared libraries
- \`installer-data/lemon-data.zip\` - installer data (MelonLoader/, dotnet/, native/)
- \`scripts/\` - device scripts (when present)
- \`manifest.json\` - package manifest (schema 1)
- \`SHA256SUMS\` - SHA-256 checksums

## Runtime RIDs

Pruned non-Android runtime RIDs: ${PRUNED_PRETTY}

## How to verify

    tar -xzf ${NAME}.tar.gz
    tools/verify-package.sh ${NAME}.tar.gz

Or against an extracted directory:

    tools/verify-package.sh ${NAME}

Set \`LEMON_SKIP_ELF=1\` to skip the ELF, NEEDED and export checks.

## Device testing

${test_status}
EOF

if [ "$HAS_CAPSTONE" = "1" ]; then
  cat >> "$PKG/PACKAGE.md" <<'EOF'

## Optional components

- Capstone 4.0.2 (`jniLibs/arm64-v8a/libcapstone.so`, BSD-3-Clause). Needed only for ARMv7 or CPP2IL_LEGACY_ARM64; the default ARM64 path does not need it. See `THIRD_PARTY_NOTICES.txt`.
EOF
else
  cat >> "$PKG/PACKAGE.md" <<'EOF'

## Optional components

None.
EOF
fi

# Build manifest.json + SHA256SUMS
if [ "$SKIP_ELF" = "1" ]; then
  printf 'SKIPPED\n' > "$TMP_ELF"
fi

python3 - "$PKG" "$NAME_BASE" "$VERSION" "$GIT_COMMIT" "$GIT_BRANCH" "$GIT_DIRTY" \
  "$DOTNET_VERSION" "$TMP_ELF" "$SKIP_ELF" "$TMP_PRUNED" <<'PY'
import datetime
import hashlib
import json
import os
import re
import sys

pkg, name, version, git_commit, git_branch, git_dirty, dotnet_version, elf_file, skip_elf, pruned_file = sys.argv[1:]
dirty = git_dirty.lower() == "true"
with open(pruned_file, encoding="utf-8") as f:
    pruned_runtime_rids = sorted({line.strip() for line in f if line.strip()})

epoch = os.environ.get("SOURCE_DATE_EPOCH")
if epoch is not None:
    try:
        ts = int(epoch)
    except ValueError:
        sys.exit("package.sh: invalid SOURCE_DATE_EPOCH: %r" % epoch)
    build_date = datetime.datetime.fromtimestamp(ts, datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
else:
    build_date = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")

def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()

def rel(path):
    return os.path.relpath(path, pkg).replace(os.sep, "/")

# Collect files in package (before manifest.json / SHA256SUMS)
files = []
for dirpath, dirnames, filenames in os.walk(pkg):
    for fn in filenames:
        p = os.path.join(dirpath, fn)
        r = rel(p)
        if r in ("manifest.json", "SHA256SUMS"):
            continue
        if not os.path.isfile(p):
            continue
        files.append((r, os.path.getsize(p), sha256_file(p)))
files.sort(key=lambda x: x[0])

# Parse ELF check output
elf_path = elf_file if elf_file else ""
elf_entries = {}
skipped = skip_elf == "1"
if not skipped:
    with open(elf_path, encoding="utf-8") as f:
        lines = f.read().splitlines()
    for line in lines:
        if not line.strip():
            continue
        m = re.match(r"^(\S+)\s+align=(\S+)\s+(.*)$", line)
        if not m:
            sys.exit("package.sh: cannot parse verify-android-elf.sh output line: %r" % line)
        status, align, path = m.groups()
        abs_path = path if os.path.isabs(path) else os.path.join(pkg, path)
        r = rel(abs_path)
        if status != "OK":
            sys.exit("package.sh: ELF check failed: %s" % line)
        mm = re.search(r"machine=([^)]+)", status)
        machine = mm.group(1) if mm else "AArch64"
        try:
            align_val = int(align)
        except ValueError:
            sys.exit("package.sh: invalid alignment in ELF output: %r" % line)
        elf_entries[r] = (align_val, machine)

size_by_path = {r: (s, h) for r, s, h in files}
sos = sorted(r for r in size_by_path if r.endswith(".so"))

native = []
for r in sos:
    s, h = size_by_path[r]
    if skipped:
        align_val, machine = None, None
    else:
        if r not in elf_entries:
            sys.exit("package.sh: missing ELF check result for %s" % r)
        align_val, machine = elf_entries[r]
    native.append({
        "path": r,
        "sha256": h,
        "size": s,
        "min_load_alignment": align_val,
        "machine": machine,
    })

cap_file = "jniLibs/arm64-v8a/libcapstone.so"
if os.path.isfile(os.path.join(pkg, *cap_file.split("/"))):
    optional_components = [{
        "name": "capstone",
        "version": "4.0.2",
        "license": "BSD-3-Clause",
        "file": cap_file,
    }]
else:
    optional_components = []

manifest = {
    "schema": 1,
    "name": name,
    "version": version,
    "git": {
        "commit": git_commit if git_commit else None,
        "branch": git_branch if git_branch else None,
        "dirty": dirty,
    },
    "build_date_utc": build_date,
    "runtime": {
        "dotnet_version": dotnet_version,
        "rid": "linux-bionic-arm64",
    },
    "native": native,
    "optional_components": optional_components,
    "pruned_runtime_rids": pruned_runtime_rids,
    "installer_data": {
        "zip": "installer-data/lemon-data.zip",
        "layout": ["MelonLoader", "dotnet", "native"],
    },
    "files": [
        {"path": r, "size": s, "sha256": h}
        for r, s, h in files
    ],
}

manifest_path = os.path.join(pkg, "manifest.json")
with open(manifest_path, "w", encoding="utf-8", newline="\n") as f:
    json.dump(manifest, f, indent=2)
    f.write("\n")

sums = [(r, h) for r, s, h in files]
sums.append(("manifest.json", sha256_file(manifest_path)))
sums.sort(key=lambda x: x[0])
with open(os.path.join(pkg, "SHA256SUMS"), "w", encoding="utf-8", newline="\n") as f:
    for r, h in sums:
        f.write("%s  %s\n" % (h, r))
PY

# Tarball
MTIME=""
if [ -n "${SOURCE_DATE_EPOCH:-}" ]; then
  MTIME="$SOURCE_DATE_EPOCH"
elif [ "${REPRODUCIBLE:-0}" = "1" ]; then
  MTIME="0"
fi
tar_args=(--sort=name --owner=0 --group=0 --numeric-owner -C "$OUT_DIR")
if [ -n "$MTIME" ]; then
  tar_args+=(--mtime="@$MTIME")
fi
LC_ALL=C tar "${tar_args[@]}" -cf - "$NAME" | gzip -n > "$TAR"

echo "Package directory: $PKG"
echo "Package archive:   $TAR"
