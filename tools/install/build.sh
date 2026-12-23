#!/usr/bin/env bash
# Builds the one-step installer: the loader, Mod Helper and mods in a folder with a double-click script.
# Usage: tools/install/build.sh LOADER_PACKAGE_DIR [--rid win-x64|linux-x64] [--mods DIR] [--out DIR]
#   --mods  folder with Btd6ModHelper.dll and mods (default: .build/btd6/port/game/Mods, from Compat/BTD-Mod-Helper/build.sh)
# Private: do not publish the result without the owner's approval. It contains no game files.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../.." && pwd)"
PKG="${1:-}"; [ -f "$PKG/installer-data/lemon-data.zip" ] || { sed -n 2,5p "$0" >&2; exit 2; }; shift
RID=win-x64; MODS="$ROOT/.build/btd6/port/game/Mods"; OUT="$ROOT/.build/install/BTD6-Android-Mods"
while [ $# -gt 0 ]; do case "$1" in --rid) RID="$2" ;; --mods) MODS="$2" ;; --out) OUT="$2" ;; *) sed -n 2,5p "$0" >&2; exit 2 ;; esac; shift 2; done
: "${DOTNET_ROOT:=$HOME/.dotnet}"; export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH" DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
CORE="$ROOT/.build/apk/installer"; COMMIT=ac443fc
[ -d "$CORE/.git" ] || git clone -q https://github.com/LemonLoader/MelonLoaderInstaller.git "$CORE"
git -C "$CORE" checkout -q "$COMMIT"
rm -rf "$OUT"; mkdir -p "$OUT"/{app,game,mods,more-mods,licences}
SOURCES="$(mktemp -d "$ROOT/.build/install-src.XXXX")"; trap 'rm -rf "$SOURCES"' EXIT
for project in "$HERE/Installer" "$ROOT/tools/pregenerate" "$ROOT/tools/mod-compat"; do
  # Built from a copy: intermediate files next to the source would break the projects' own scripts.
  copy="$SOURCES/$(basename "$project")"; cp -r "$project" "$copy"; rm -rf "$copy"/{bin,obj}
  dotnet publish "$copy" -c Release -r "$RID" --self-contained -p:InstallerDir="$CORE" -p:DebugType=none -o "$OUT/app" -v q
done
cp "$PKG/installer-data/lemon-data.zip" "$OUT/app/"
cp "$HERE"/{README.txt,install.cmd,export-logs.cmd} "$OUT/"; sed -i 's/$/\r/' "$OUT/README.txt"
# A first set that is small and easy to judge; the rest is one move away.
for mod in "$MODS"/*.dll; do case "$(basename "$mod")" in Btd6ModHelper.dll | CardMonkey.dll | RetryAnywhere.dll | FasterForward.dll) cp "$mod" "$OUT/mods/" ;; *) cp "$mod" "$OUT/more-mods/" ;; esac; done
cp "$ROOT/LICENSE.md" "$OUT/licences/LemonLoader-Apache-2.0.md"; cp "$ROOT/NOTICE.txt" "$OUT/licences/"
cp "$CORE/LICENSE" "$OUT/licences/GPL-3.0.txt"
# GPL-3.0 asks for the source of what is given on.
S="$OUT/licences/source"; mkdir -p "$S"
cp -r "$HERE/Installer" "$S/Installer"; rm -rf "$S/Installer"/{bin,obj}; cp -r "$ROOT/tools/pregenerate" "$S/"; rm -rf "$S/pregenerate"/{bin,obj}
cp -r "$ROOT/tools/mod-compat" "$S/"; rm -rf "$S/mod-compat"/{bin,obj}; cp "$ROOT/Compat/BTD-Mod-Helper/android.patch" "$S/"
{
  echo "Installer: the folder Installer, with https://github.com/LemonLoader/MelonLoaderInstaller at $COMMIT, GPL-3.0"
  echo "BTD Mod Helper: https://github.com/gurrenm3/BTD-Mod-Helper at $(sed -n 's/^COMMIT=\([0-9a-f]*\).*/\1/p' "$ROOT/Compat/BTD-Mod-Helper/build.sh"), with android.patch, GPL-3.0"
  for mod in "$ROOT"/.build/btd6/mods/*/; do [ ! -d "$mod.git" ] || echo "$(basename "$mod"): $(git -C "$mod" remote get-url origin) at $(git -C "$mod" rev-parse HEAD), GPL-3.0"; done
} > "$S/SOURCES.txt"
echo "$OUT"
