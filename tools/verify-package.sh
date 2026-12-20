#!/usr/bin/env bash
# Verifies a LemonLoader Android developer test package directory or tarball.
# Usage: tools/verify-package.sh PKG_DIR_OR_TARGZ
# Env: LEMON_SKIP_ELF=1 skips ELF/NEEDED/export checks.
# Exit: 0 all non-skipped checks pass, 1 any failure, 2 usage error.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

usage() {
  echo "Usage: tools/verify-package.sh PKG_DIR_OR_TARGZ" >&2
  exit 2
}

[ $# -eq 1 ] || usage
ARG="$1"
[ -n "$ARG" ] || usage
[ -e "$ARG" ] || { echo "verify-package.sh: no such path: $ARG" >&2; exit 2; }

TMP_DIR=""
cleanup() {
  if [ -n "$TMP_DIR" ]; then
    rm -rf "$TMP_DIR"
  fi
}
trap cleanup EXIT

if [ -f "$ARG" ]; then
  case "$ARG" in
    *.tar.gz|*.tgz) ;;
    *)
      echo "verify-package.sh: not a package archive: $ARG" >&2
      exit 2
      ;;
  esac
  TMP_DIR="$(mktemp -d)"
  if ! tar -xzf "$ARG" -C "$TMP_DIR"; then
    echo "FAIL: cannot extract archive: $ARG"
    echo "FAILED"
    exit 1
  fi
  shopt -s nullglob dotglob
  entries=("$TMP_DIR"/*)
  shopt -u nullglob dotglob
  if [ "${#entries[@]}" -eq 1 ] && [ -d "${entries[0]}" ]; then
    PKG="${entries[0]}"
  else
    PKG="$TMP_DIR"
  fi
elif [ -d "$ARG" ]; then
  PKG="$ARG"
else
  usage
fi
PKG="$(cd "$PKG" && pwd)"

fail=0
pass() {
  echo "PASS: $*"
}
failed() {
  echo "FAIL: $*"
  fail=1
}

# --- manifest.json ---
if [ ! -f "$PKG/manifest.json" ]; then
  failed "manifest.json is missing"
else
  if msg="$(python3 - "$PKG/manifest.json" 2>&1 <<'PY'
import json, sys
p = sys.argv[1]
try:
    with open(p, encoding="utf-8") as f:
        m = json.load(f)
except Exception as e:
    print("cannot parse JSON: %s" % e)
    sys.exit(1)
if not isinstance(m, dict):
    print("manifest is not an object")
    sys.exit(1)
req_top = ["schema", "name", "version", "git", "build_date_utc", "runtime", "native", "files", "installer_data", "pruned_runtime_rids", "optional_components"]
missing = [k for k in req_top if k not in m]
if missing:
    print("missing keys: %s" % ", ".join(missing))
    sys.exit(1)
if m["schema"] != 1:
    print("schema must be 1, got %r" % (m["schema"],))
    sys.exit(1)
if not isinstance(m["git"], dict) or not all(k in m["git"] for k in ("commit", "branch", "dirty")):
    print("git must have commit, branch, dirty")
    sys.exit(1)
if not isinstance(m["runtime"], dict) or not all(k in m["runtime"] for k in ("dotnet_version", "rid")):
    print("runtime must have dotnet_version, rid")
    sys.exit(1)
if not isinstance(m["native"], list):
    print("native must be a list")
    sys.exit(1)
if not isinstance(m["files"], list):
    print("files must be a list")
    sys.exit(1)
idm = m["installer_data"]
if not isinstance(idm, dict) or not all(k in idm for k in ("zip", "layout")):
    print("installer_data must have zip, layout")
    sys.exit(1)
if idm["zip"] != "installer-data/lemon-data.zip":
    print("installer_data.zip must be installer-data/lemon-data.zip, got %r" % (idm["zip"],))
    sys.exit(1)
if idm["layout"] != ["MelonLoader", "dotnet", "native"]:
    print("installer_data.layout must be [MelonLoader, dotnet, native], got %r" % (idm["layout"],))
    sys.exit(1)
pr = m["pruned_runtime_rids"]
if not isinstance(pr, list) or not all(isinstance(x, str) for x in pr):
    print("pruned_runtime_rids must be a list of strings")
    sys.exit(1)
for e in m["files"]:
    if not isinstance(e, dict) or not all(k in e for k in ("path", "size", "sha256")):
        print("files entry missing path/size/sha256")
        sys.exit(1)
print("OK")
PY
)"; then
    pass "manifest.json parses and has required keys"
  else
    failed "manifest.json invalid: $msg"
  fi
fi

# --- listed files exist with size and sha256 ---
if [ -f "$PKG/manifest.json" ]; then
  if msg="$(python3 - "$PKG" 2>&1 <<'PY'
import hashlib, json, os, sys
pkg = sys.argv[1]
try:
    m = json.load(open(os.path.join(pkg, "manifest.json"), encoding="utf-8"))
    entries = m["files"]
except Exception as e:
    print("cannot read manifest files list: %s" % e)
    sys.exit(1)
errs = []
for e in entries:
    r = e["path"]
    p = os.path.join(pkg, *r.split("/"))
    if not os.path.isfile(p):
        errs.append("missing file: %s" % r)
        continue
    size = os.path.getsize(p)
    if size != e["size"]:
        errs.append("size mismatch for %s: expected %s, got %s" % (r, e["size"], size))
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    if h.hexdigest() != e["sha256"]:
        errs.append("sha256 mismatch for %s" % r)
if errs:
    print("\n".join(errs))
    sys.exit(1)
PY
)"; then
    pass "every listed file exists with matching size and sha256"
  else
    while IFS= read -r line; do
      [ -n "$line" ] && failed "$line"
    done <<< "$msg"
  fi
fi

# --- no extra files ---
if [ -f "$PKG/manifest.json" ]; then
  if msg="$(python3 - "$PKG" 2>&1 <<'PY'
import json, os, sys
pkg = sys.argv[1]
try:
    m = json.load(open(os.path.join(pkg, "manifest.json"), encoding="utf-8"))
    listed = {e["path"] for e in m["files"]}
except Exception as e:
    print("cannot read manifest files list: %s" % e)
    sys.exit(1)
allowed = listed | {"manifest.json", "SHA256SUMS"}
extras = []
for dirpath, dirnames, filenames in os.walk(pkg):
    for fn in filenames:
        p = os.path.join(dirpath, fn)
        if not os.path.isfile(p):
            continue
        r = os.path.relpath(p, pkg).replace(os.sep, "/")
        if r not in allowed:
            extras.append(r)
if extras:
    for r in sorted(extras):
        print("extra file not listed in manifest: %s" % r)
    sys.exit(1)
PY
)"; then
    pass "no extra files exist that are not listed"
  else
    while IFS= read -r line; do
      [ -n "$line" ] && failed "$line"
    done <<< "$msg"
  fi
fi

# --- optional_components ---
if [ -f "$PKG/manifest.json" ]; then
  if msg="$(python3 - "$PKG" 2>&1 <<'PY'
import hashlib, json, os, sys, zipfile
pkg = sys.argv[1]
try:
    m = json.load(open(os.path.join(pkg, "manifest.json"), encoding="utf-8"))
    oc = m.get("optional_components")
    files = {e["path"]: e for e in m["files"]}
    native = {n["path"]: n for n in m["native"]}
except Exception as e:
    print("cannot read manifest: %s" % e)
    sys.exit(1)
if not isinstance(oc, list):
    print("optional_components must be a list")
    sys.exit(1)
if os.environ.get("LEMON_SKIP_ELF", "0") != "1":
    skip_elf = False
else:
    skip_elf = True
errs = []
seen = set()
for c in oc:
    if not isinstance(c, dict) or not all(k in c for k in ("name", "version", "license", "file")):
        errs.append("optional_components entry missing name/version/license/file")
        continue
    name = c["name"]
    if name in seen:
        errs.append("duplicate optional component: %s" % name)
    seen.add(name)
    if name != "capstone" or c["version"] != "4.0.2" or c["license"] != "BSD-3-Clause":
        errs.append("unsupported optional component: %s %s (%s)" % (name, c["version"], c["license"]))
    relp = c["file"]
    if relp != "jniLibs/arm64-v8a/libcapstone.so":
        errs.append("unexpected optional component file: %s" % relp)
    p = os.path.join(pkg, *relp.split("/"))
    if not os.path.isfile(p):
        errs.append("optional component file is missing: %s" % relp)
        continue
    fe = files.get(relp)
    if fe is None:
        errs.append("optional component file not listed in files: %s" % relp)
    else:
        if os.path.getsize(p) != fe["size"]:
            errs.append("optional component size mismatch for %s" % relp)
        h = hashlib.sha256()
        with open(p, "rb") as f:
            for chunk in iter(lambda: f.read(65536), b""):
                h.update(chunk)
        if h.hexdigest() != fe["sha256"]:
            errs.append("optional component sha256 mismatch for %s" % relp)
    ne = native.get(relp)
    if ne is None:
        errs.append("optional component file not listed in native: %s" % relp)
    elif not skip_elf:
        al = ne.get("min_load_alignment")
        if not isinstance(al, int) or al < 16384:
            errs.append("optional component %s min_load_alignment=%r (< 16384)" % (relp, al))
    try:
        with zipfile.ZipFile(os.path.join(pkg, "installer-data", "lemon-data.zip")) as z:
            znames = set(z.namelist())
    except Exception as e:
        errs.append("cannot read installer data zip for optional components: %s" % e)
        znames = set()
    if ("native/" + relp.rsplit("/", 1)[-1]) not in znames:
        errs.append("optional component missing from installer data zip native/: %s" % relp)
if oc:
    np = os.path.join(pkg, "THIRD_PARTY_NOTICES.txt")
    if not os.path.isfile(np):
        errs.append("THIRD_PARTY_NOTICES.txt is missing for optional components")
    else:
        text = open(np, encoding="utf-8").read()
        for token in ("Capstone", "COSEINC", "LLVM", "University of Illinois"):
            if token not in text:
                errs.append("THIRD_PARTY_NOTICES.txt is missing attribution: %s" % token)
if errs:
    print("\n".join(errs))
    sys.exit(1)
PY
)"; then
    pass "optional_components are valid, match files/hashes/native/zip and notices"
  else
    while IFS= read -r line; do
      [ -n "$line" ] && failed "$line"
    done <<< "$msg"
  fi
fi

# --- SHA256SUMS ---
if [ ! -f "$PKG/SHA256SUMS" ]; then
  failed "SHA256SUMS is missing"
else
  if out="$(cd "$PKG" && sha256sum -c SHA256SUMS 2>&1)"; then
    pass "SHA256SUMS agrees with sha256sum -c"
  else
    failed "SHA256SUMS check failed: $(printf '%s' "$out" | tr '\n' '; ')"
  fi
fi

# --- installer data zip ---
DATA_ZIP="$PKG/installer-data/lemon-data.zip"
if [ ! -f "$DATA_ZIP" ]; then
  failed "installer data zip is missing: installer-data/lemon-data.zip"
else
  if msg="$(python3 - "$DATA_ZIP" 2>&1 <<'PY'
import sys, zipfile
zp = sys.argv[1]
try:
    z = zipfile.ZipFile(zp)
except Exception as e:
    print("cannot open zip: %s" % e)
    sys.exit(1)
names = z.namelist()
if not names:
    print("zip is empty")
    sys.exit(1)
top = set()
errs = []
for n in names:
    if not n or n.startswith("/") or "\\" in n:
        errs.append("invalid zip entry name: %r" % n)
        continue
    is_dir = n.endswith("/")
    p = n[:-1] if is_dir else n
    if "/" not in p:
        if is_dir:
            top.add(p)
        else:
            errs.append("root-level file in zip: %s" % n)
    else:
        top.add(p.split("/", 1)[0])
expected = {"MelonLoader", "dotnet", "native"}
if top != expected:
    errs.append("top-level folders are %s, expected MelonLoader, dotnet, native" % sorted(top))
if errs:
    print("\n".join(errs))
    sys.exit(1)
PY
)"; then
    pass "installer data zip has exactly three top-level folders: MelonLoader, dotnet, native"
  else
    while IFS= read -r line; do
      [ -n "$line" ] && failed "installer data zip: $line"
    done <<< "$msg"
  fi

  if msg="$(python3 - "$DATA_ZIP" 2>&1 <<'PY'
import sys, zipfile
try:
    z = zipfile.ZipFile(sys.argv[1])
except Exception as e:
    print("cannot open zip: %s" % e)
    sys.exit(1)
names = set(z.namelist())
errs = []
for req in ("native/libmain.so", "native/libBootstrap.so", "native/libdobby.so"):
    if req not in names:
        errs.append("missing %s" % req)
if any(n.rsplit("/", 1)[-1] == "libunity.so" for n in names):
    errs.append("libunity.so must not be included")
if errs:
    print("\n".join(errs))
    sys.exit(1)
PY
)"; then
    pass "installer data zip native/ has libmain.so, libBootstrap.so and libdobby.so"
  else
    while IFS= read -r line; do
      [ -n "$line" ] && failed "installer data zip: $line"
    done <<< "$msg"
  fi

  if msg="$(python3 - "$PKG" "$DATA_ZIP" 2>&1 <<'PY'
import hashlib, os, sys, zipfile
pkg, zp = sys.argv[1], sys.argv[2]

def sha256_bytes(data):
    return hashlib.sha256(data).hexdigest()

def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()

try:
    z = zipfile.ZipFile(zp)
except Exception as e:
    print("cannot open zip: %s" % e)
    sys.exit(1)
errs = []
for info in z.infolist():
    if info.is_dir():
        continue
    name = info.filename
    data = z.read(info)
    zh = sha256_bytes(data)
    if name.startswith("MelonLoader/"):
        rel = name[len("MelonLoader/"):]
        cands = [os.path.join(pkg, "MelonLoader", *rel.split("/"))]
    elif name.startswith("dotnet/"):
        rel = name[len("dotnet/"):]
        cands = [os.path.join(pkg, "dotnet", *rel.split("/"))]
    elif name.startswith("native/"):
        rel = name[len("native/"):]
        cands = [
            os.path.join(pkg, "jniLibs", "arm64-v8a", *rel.split("/")),
            os.path.join(pkg, "BaseLibs", "openssl", *rel.split("/")),
        ]
    else:
        errs.append("unexpected zip entry: %s" % name)
        continue
    counterpart = next((c for c in cands if os.path.isfile(c)), None)
    if counterpart is None:
        errs.append("no package counterpart for zip entry: %s" % name)
        continue
    if sha256_file(counterpart) != zh:
        errs.append("sha256 mismatch for zip entry %s vs %s" % (name, os.path.relpath(counterpart, pkg).replace(os.sep, "/")))
if errs:
    print("\n".join(errs))
    sys.exit(1)
PY
)"; then
    pass "every installer data zip file matches its package tree counterpart by sha256"
  else
    while IFS= read -r line; do
      [ -n "$line" ] && failed "installer data zip: $line"
    done <<< "$msg"
  fi
fi

# --- no non-allowed runtime RID directories under MelonLoader ---
if [ ! -d "$PKG/MelonLoader" ]; then
  failed "MelonLoader directory is missing"
else
  if msg="$(python3 - "$PKG/MelonLoader" 2>&1 <<'PY'
import os, sys
root = sys.argv[1]
allowed = {"linux-bionic-arm64", "linux", "unix", "any"}
bad = []
for dirpath, dirnames, filenames in os.walk(root):
    if os.path.basename(dirpath) == "runtimes":
        for d in sorted(dirnames):
            if d not in allowed:
                bad.append(os.path.relpath(os.path.join(dirpath, d), root).replace(os.sep, "/"))
if bad:
    for b in sorted(bad):
        print("non-allowed runtime RID directory: %s" % b)
    sys.exit(1)
PY
)"; then
    pass "no non-allowed runtimes/<rid> directories remain under MelonLoader"
  else
    while IFS= read -r line; do
      [ -n "$line" ] && failed "$line"
    done <<< "$msg"
  fi
fi

# --- ELF / NEEDED / exports ---
SKIP_ELF="${LEMON_SKIP_ELF:-0}"
if [ "$SKIP_ELF" = "1" ]; then
  echo "SKIPPED: ELF/NEEDED/export checks (LEMON_SKIP_ELF=1)"
else
  mapfile -t sos < <(find "$PKG" -type f -name '*.so' | LC_ALL=C sort)
  if [ "${#sos[@]}" -eq 0 ]; then
    failed "no .so files found in package"
  else
    # AArch64 + alignment
    if elf_out="$(bash "$ROOT/tools/verify-android-elf.sh" "${sos[@]}" 2>&1)"; then
      pass "all .so files are AArch64 with min PT_LOAD alignment >= 16384"
    else
      failed "ELF check failed:"
      while IFS= read -r line; do
        [ -n "$line" ] && echo "  $line"
      done <<< "$elf_out"
      fail=1
    fi

    # NEEDED resolution
    so_dirs=()
    for f in "${sos[@]}"; do
      d="$(dirname "$f")"
      found=0
      for x in "${so_dirs[@]:-}"; do
        [ "$x" = "$d" ] && found=1 && break
      done
      [ "$found" -eq 1 ] || so_dirs+=("$d")
    done
    lib_args=()
    for d in "${so_dirs[@]}"; do
      lib_args+=(--lib-dir "$d")
    done
    if dep_out="$(bash "$ROOT/tools/check-so-deps.sh" "${lib_args[@]}" "${sos[@]}" 2>&1)"; then
      pass "all NEEDED entries resolve"
    else
      failed "NEEDED check failed:"
      while IFS= read -r line; do
        [ -n "$line" ] && echo "  $line"
      done <<< "$dep_out"
      fail=1
    fi

    # libcoreclr.so exports
    shared_root="$PKG/dotnet/shared/Microsoft.NETCore.App"
    shopt -s nullglob
    shared_dirs=("$shared_root"/*/)
    shopt -u nullglob
    shared_version=""
    if [ "${#shared_dirs[@]}" -eq 1 ]; then
      shared_version="$(basename "${shared_dirs[0]%/}")"
    fi

    NM=""
    if [ -n "${ANDROID_NDK_HOME:-}" ]; then
      if [ -x "$ANDROID_NDK_HOME/toolchains/llvm/prebuilt/linux-x86_64/bin/llvm-nm" ]; then
        NM="$ANDROID_NDK_HOME/toolchains/llvm/prebuilt/linux-x86_64/bin/llvm-nm"
      else
        shopt -s nullglob
        nm_candidates=("$ANDROID_NDK_HOME"/toolchains/llvm/prebuilt/*/bin/llvm-nm)
        shopt -u nullglob
        if [ "${#nm_candidates[@]}" -gt 0 ] && [ -x "${nm_candidates[0]}" ]; then
          NM="${nm_candidates[0]}"
        fi
      fi
    fi

    if [ -z "$NM" ]; then
      failed "llvm-nm not found under ANDROID_NDK_HOME"
    elif [ -z "$shared_version" ]; then
      failed "cannot find single runtime dir under dotnet/shared/Microsoft.NETCore.App"
    else
      libcoreclr="$shared_root/$shared_version/libcoreclr.so"
      if [ ! -f "$libcoreclr" ]; then
        failed "missing $libcoreclr"
      else
        nm_out="$("$NM" -D "$libcoreclr" 2>/dev/null || true)"
        missing_syms=()
        for sym in mono_melonloader_set_thread_checker mono_melonloader_thread_suspend_reload; do
          if grep -qE "(^|[[:space:]])${sym}\$" <<< "$nm_out"; then
            :
          else
            missing_syms+=("$sym")
          fi
        done
        if [ "${#missing_syms[@]}" -eq 0 ]; then
          pass "libcoreclr.so exports mono_melonloader_set_thread_checker and mono_melonloader_thread_suspend_reload"
        else
          failed "libcoreclr.so missing exports: ${missing_syms[*]}"
        fi
      fi
    fi

    # framework folder must be one hostfxr can resolve (deps.json present, listed assets present, Android RID)
    if layout_out="$(python3 -I "$(dirname "${BASH_SOURCE[0]}")/check-framework-layout.py" "$PKG/dotnet" 2>&1)"; then
      pass "dotnet/ framework layout is resolvable by hostfxr (Microsoft.NETCore.App.deps.json and listed assets present)"
    else
      failed "dotnet/ framework layout: $(tr '\n' ';' <<< "$layout_out")"
    fi

    # hostpolicy must carry Runtime/patches/0002 (stock 10.0.16 truncates tagged Android pointers -> Mono crash)
    hp="$(ls "$PKG"/dotnet/shared/Microsoft.NETCore.App/*/libhostpolicy.so 2>/dev/null | head -1)"
    if [ -z "$hp" ]; then
      failed "dotnet/ has no shared/Microsoft.NETCore.App/*/libhostpolicy.so"
    else
      hp_rc=0; hp_out="$(python3 -I "$(dirname "${BASH_SOURCE[0]}")/check-hostpolicy-contract.py" "$hp" 2>&1)" || hp_rc=$?
      case "$hp_rc" in
        0) pass "libhostpolicy.so formats HOST_RUNTIME_CONTRACT into a 19-byte buffer (patch 0002)" ;;
        1) failed "$hp_out" ;;
        *) echo "NOTE: libhostpolicy.so not checked for patch 0002 (not an analyzable arm64 ELF): $hp_out" ;;
      esac
    fi

    # host/fxr version equals shared runtime version
    fxr_root="$PKG/dotnet/host/fxr"
    shopt -s nullglob
    fxr_dirs=("$fxr_root"/*/)
    shopt -u nullglob
    if [ "${#fxr_dirs[@]}" -eq 1 ]; then
      fxr_version="$(basename "${fxr_dirs[0]%/}")"
      if [ -n "$shared_version" ] && [ "$fxr_version" = "$shared_version" ]; then
        pass "dotnet/host/fxr version equals shared runtime version ($shared_version)"
      else
        failed "dotnet/host/fxr version ($fxr_version) does not equal shared runtime version (${shared_version:-none})"
      fi
    else
      failed "expected exactly one version directory under dotnet/host/fxr, found ${#fxr_dirs[@]}"
    fi

    # manifest runtime version matches
    manifest_rt="$(python3 - "$PKG/manifest.json" <<'PY'
import json, sys
try:
    m = json.load(open(sys.argv[1], encoding="utf-8"))
    print(m.get("runtime", {}).get("dotnet_version", ""))
except Exception:
    print("")
PY
)"
    if [ -n "$manifest_rt" ] && [ -n "$shared_version" ] && [ "$manifest_rt" = "$shared_version" ]; then
      pass "manifest runtime version matches ($manifest_rt)"
    else
      failed "manifest runtime version (${manifest_rt:-none}) does not match shared runtime version (${shared_version:-none})"
    fi
  fi
fi

if [ "$fail" -eq 0 ]; then
  if [ "$SKIP_ELF" = "1" ]; then
    echo "VERIFIED (ELF checks skipped)"
  else
    echo "VERIFIED"
  fi
  exit 0
else
  echo "FAILED"
  exit 1
fi
