#!/usr/bin/env bash
# Downloads the authorized Unity test fixture APK and verifies its SHA-256 and contents.
#
# Fixture: NeonDrop (https://github.com/alitutkac/NeonDrop), MIT License, Copyright (c) 2026 Ali Tutkaç, which
# permits use, copying and modification. Unity 6000.4.2f1, IL2CPP, arm64-v8a, IL2CPP metadata version 39,
# package id com.mycompany.neondrop. No Unity account or purchase is needed to obtain it.
#
# Usage: tools/fixtures/fetch-fixture.sh [output-dir]     (default: .build/fixtures)
set -euo pipefail

URL="https://github.com/alitutkac/NeonDrop/releases/download/v1.0.0/NeonDrop.apk"
SHA256="75c6c3c56a42dc3fa553117a46ec2dda8823dfc03ba6eb426085d2a8bc642d55"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="${1:-$ROOT/.build/fixtures}"
APK="$OUT/NeonDrop.apk"
mkdir -p "$OUT"

if [ ! -f "$APK" ] || [ "$(sha256sum "$APK" | cut -d' ' -f1)" != "$SHA256" ]; then
  curl -sSfL -o "$APK.part" "$URL"
  mv "$APK.part" "$APK"
fi
actual="$(sha256sum "$APK" | cut -d' ' -f1)"
[ "$actual" = "$SHA256" ] || { echo "SHA-256 mismatch for $APK: $actual" >&2; exit 1; }

# Independent content checks (python3 stdlib): arm64 IL2CPP libs present, metadata version 39.
python3 -I - "$APK" <<'PY'
import struct, sys, zipfile
z = zipfile.ZipFile(sys.argv[1]); names = set(z.namelist())
need = ["lib/arm64-v8a/libil2cpp.so", "lib/arm64-v8a/libunity.so", "lib/arm64-v8a/libmain.so",
        "assets/bin/Data/Managed/Metadata/global-metadata.dat", "AndroidManifest.xml"]
missing = [n for n in need if n not in names]
if missing: sys.exit("fixture is missing: " + ", ".join(missing))
magic, ver = struct.unpack("<II", z.read("assets/bin/Data/Managed/Metadata/global-metadata.dat")[:8])
if magic != 0xFAB11BAF or ver != 39: sys.exit("unexpected metadata header magic=%08x version=%d" % (magic, ver))
print("fixture OK: arm64 IL2CPP, metadata v%d, %d entries" % (ver, len(names)))
PY
echo "$APK"
