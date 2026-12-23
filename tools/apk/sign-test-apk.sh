#!/usr/bin/env bash
# Signs a test APK with a throwaway key that stays in .build/apk/test-key.p12, so that test builds from the same checkout
# can be installed over each other. Never use that key for anything but test builds.
# Usage: tools/apk/sign-test-apk.sh IN.apk OUT.apk
set -euo pipefail
unset JAVA_TOOL_OPTIONS _JAVA_OPTIONS # they only add noise here; nothing is downloaded by Java
[ $# = 2 ] && [ -f "$1" ] || { sed -n 2,4p "$0" >&2; exit 2; }
HERE="$(cd "$(dirname "$0")" && pwd)"; . "$HERE/apksig.sh"
KEY="$HERE/../../.build/apk/test-key.p12"
[ -f "$KEY" ] || keytool -genkeypair -alias test -keyalg RSA -keysize 2048 -validity 10000 -storetype PKCS12 \
  -dname "CN=LemonLoader test build" -keystore "$KEY" -storepass android >/dev/null
java -cp "$JAR" "$HERE/Resign.java" "$1" "$2" "$KEY"
