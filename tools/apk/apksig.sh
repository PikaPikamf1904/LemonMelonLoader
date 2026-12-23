# Sourced: sets JAR to Android's apksig library (Apache-2.0), downloaded from Google's Maven and SHA-256 pinned.
JAR_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)/.build/apk/apksig"; mkdir -p "$JAR_DIR"
JAR="$JAR_DIR/apksig-8.5.0.jar"; JAR_SHA=c4f6fdf2148490296f422a7eb37647ea11d1c3b02f1f2349c33ce257f3c29b1f
if [ ! -f "$JAR" ] || [ "$(sha256sum "$JAR" | cut -d' ' -f1)" != "$JAR_SHA" ]; then
  curl -fsSL -o "$JAR" https://dl.google.com/dl/android/maven2/com/android/tools/build/apksig/8.5.0/apksig-8.5.0.jar
  [ "$(sha256sum "$JAR" | cut -d' ' -f1)" = "$JAR_SHA" ] || { echo "FAIL: apksig jar hash mismatch" >&2; exit 1; }
fi
