#!/usr/bin/env bash
# Independent checks of a patched LemonLoader test APK.
# Usage: tools/apk/verify-apk.sh APK PACKAGE_DIR PKG_ID [ORIGINAL_APK]   (default original: .build/apk/fixture/NeonDrop.apk)
# Uses Android's own apksig library (Apache-2.0, downloaded from Google's Maven and SHA-256 pinned).
# Nothing here installs or runs the APK; it proves structure and signature, not runtime behaviour.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../.." && pwd)"
APK="${1:?apk}"; PKGDIR="${2:?package dir}"; PKGID="${3:?package id}"; ORIG="${4:-$ROOT/.build/apk/fixture/NeonDrop.apk}"
WORK="$ROOT/.build/apk"; mkdir -p "$WORK/apksig"
JAR="$WORK/apksig/apksig-8.5.0.jar"; JAR_SHA=c4f6fdf2148490296f422a7eb37647ea11d1c3b02f1f2349c33ce257f3c29b1f
if [ ! -f "$JAR" ] || [ "$(sha256sum "$JAR" | cut -d' ' -f1)" != "$JAR_SHA" ]; then
  curl -fsSL -o "$JAR" https://dl.google.com/dl/android/maven2/com/android/tools/build/apksig/8.5.0/apksig-8.5.0.jar
  [ "$(sha256sum "$JAR" | cut -d' ' -f1)" = "$JAR_SHA" ] || { echo "FAIL: apksig jar hash mismatch" >&2; exit 1; }
fi
javac -cp "$JAR" -d "$WORK/apksig" "$HERE/Verify.java" 2>/dev/null
fail=0; ok(){ echo "PASS: $1"; }; bad(){ echo "FAIL: $1"; fail=1; }
out="$(java -cp "$JAR:$WORK/apksig" Verify "$APK" 2>/dev/null || true)"; echo "$out" | sed 's/^/  /'
grep -q '^verified=true' <<<"$out" && ok "apksig verifies the signature" || bad "apksig verification"
grep -q 'v2=true' <<<"$out" && ok "v2 signature present" || bad "v2 signature missing"
python3 -I - "$APK" "$PKGDIR" "$PKGID" "$HERE" <<'PY' && ok "structure, manifest and payload" || bad "structure, manifest or payload"
import sys, zipfile, hashlib
apk, pkgdir, pkgid, here = sys.argv[1:5]
z = zipfile.ZipFile(apk); assert z.testzip() is None, "corrupt zip entry"
src = open(here + "/axml.py").read().split("z=zipfile.ZipFile(sys.argv[1])")[0]
g = {}; exec(src, g)
tags = g["parse"](z.read("AndroidManifest.xml"))
man = dict(tags[0][1]); app = dict(dict(tags)["application"])
assert man["package"] == pkgid, man["package"]
assert app.get("debuggable") == "true", "not debuggable"
assert app.get("extractNativeLibs") == "true", "extractNativeLibs must be true (libs are deflated)"
def sha(b): return hashlib.sha256(b).hexdigest()
pairs = [("lib/arm64-v8a/libBootstrap.so", "jniLibs/arm64-v8a/libBootstrap.so"),
         ("lib/arm64-v8a/libmain.so", "jniLibs/arm64-v8a/libmain.so"),
         ("lib/arm64-v8a/libdobby.so", "jniLibs/arm64-v8a/libdobby.so"),
         ("assets/dotnet/shared/Microsoft.NETCore.App/10.0.16/libcoreclr.so", "dotnet/shared/Microsoft.NETCore.App/10.0.16/libcoreclr.so"),
         ("assets/dotnet/shared/Microsoft.NETCore.App/10.0.16/libhostpolicy.so", "dotnet/shared/Microsoft.NETCore.App/10.0.16/libhostpolicy.so"),
         ("assets/dotnet/host/fxr/10.0.16/libhostfxr.so", "dotnet/host/fxr/10.0.16/libhostfxr.so")]
for a, p in pairs:
    assert sha(z.read(a)) == sha(open(pkgdir + "/" + p, "rb").read()), "differs from package: " + a
names = z.namelist()
assert "assets/lemon_patch_date.txt" in names and any(n.startswith("assets/MelonLoader/") for n in names)
assert "assets/MelonLoader/Dependencies/Il2CppAssemblyGenerator/Il2CppAssemblyGenerator.dll" in names
import subprocess, tempfile, os
with tempfile.TemporaryDirectory() as td:
    for n in names:
        if n.startswith("assets/dotnet/") and not n.endswith("/"):
            dest = os.path.join(td, n[len("assets/"):]); os.makedirs(os.path.dirname(dest), exist_ok=True)
            open(dest, "wb").write(z.read(n))
    r = subprocess.run([sys.executable, "-I", here + "/../check-framework-layout.py", os.path.join(td, "dotnet")], capture_output=True, text=True)
    assert r.returncode == 0, "framework layout inside the APK: " + (r.stdout + r.stderr).strip()
    print("  framework layout inside the APK:", r.stdout.strip())
    hp = os.path.join(td, "dotnet/shared/Microsoft.NETCore.App/10.0.16/libhostpolicy.so")
    r = subprocess.run([sys.executable, "-I", here + "/../check-hostpolicy-contract.py", hp], capture_output=True, text=True)
    assert r.returncode == 0, "hostpolicy inside the APK: " + (r.stdout + r.stderr).strip()
    print("  hostpolicy inside the APK:", r.stdout.strip().split(": ", 1)[-1])
    # The game's own libil2cpp.so must export everything Bootstrap and class injection look up.
    r = subprocess.run([sys.executable, "-I", here + "/../check-il2cpp-exports.py", apk], capture_output=True, text=True)
    assert r.returncode == 0, "libil2cpp.so exports: " + (r.stdout + r.stderr).strip()
    print("  libil2cpp.so exports:", "; ".join(l.strip() for l in r.stdout.splitlines()[:2]))
    for f in ("Microsoft.NETCore.App.deps.json", "Microsoft.NETCore.App.runtimeconfig.json"):
        a = "assets/dotnet/shared/Microsoft.NETCore.App/10.0.16/" + f
        assert sha(z.read(a)) == sha(open(pkgdir + "/dotnet/shared/Microsoft.NETCore.App/10.0.16/" + f, "rb").read()), "differs from package: " + a
print("  manifest:", {k: app.get(k) for k in ("debuggable", "extractNativeLibs", "requestLegacyExternalStorage")})
print("  payload files match package:", len(pairs))
PY
# The game's own native libraries (libunity.so, libil2cpp.so, ...) must be untouched; only libmain.so is replaced.
if [ -f "$ORIG" ]; then
  out="$(python3 -I "$HERE/check-game-libs.py" "$ORIG" "$APK" 2>&1)" && ok "game native libraries unchanged" \
    || bad "game native libraries changed by patching"
  echo "$out" | sed 's/^/  /'
else
  bad "original APK not found at $ORIG (needed to check that game libraries are unchanged)"
fi
echo "SHA-256 $(sha256sum "$APK" | cut -d' ' -f1)  $APK"
[ "$fail" = 0 ] && echo "APK_VERIFIED (static checks only; not run on a device)" || { echo "APK_FAILED"; exit 1; }
