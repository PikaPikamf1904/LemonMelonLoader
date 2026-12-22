#!/usr/bin/env bash
# Build BTD Mod Helper for LemonLoader (Android): upstream source at a pinned commit + android.patch.
# Usage: build.sh --game-assemblies DIR [--source DIR] [--work DIR] [MOD_SOURCE_DIR...]
#   --game-assemblies  the Il2CppAssemblies folder that LemonLoader generated from your own copy of the game
#   --source           an existing clone of upstream (default: clone it from GitHub)
#   MOD_SOURCE_DIR     mods that use Mod Helper, compiled afterwards against the result
# Needs a finished tools/build.sh (for MelonLoader itself). Results: <work>/game/Mods. Nothing here contains game code.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../.." && pwd)"
URL=https://github.com/gurrenm3/BTD-Mod-Helper
COMMIT=1ba9e4efa0f9563760db9d2cedbff857c5dea664   # 3.6.15, for BTD6 58.2
GAME_ASM="" SOURCE="" WORK="$ROOT/.build/btd6/port" MODS=()
while [ $# -gt 0 ]; do
  case "$1" in
    --game-assemblies) GAME_ASM="$(cd "$2" && pwd)"; shift 2 ;;
    --source) SOURCE="$(cd "$2" && pwd)"; shift 2 ;;
    --work) WORK="$2"; shift 2 ;;
    -*) sed -n '2,8p' "$0" >&2; exit 2 ;;
    *) MODS+=("$(cd "$1" && pwd)"); shift ;;
  esac
done
[ -f "$GAME_ASM/Assembly-CSharp.dll" ] || { echo "build.sh: --game-assemblies must hold Assembly-CSharp.dll" >&2; exit 2; }
ML="$ROOT/Output/Release/MelonLoader/net8"
[ -f "$ML/MelonLoader.dll" ] || { echo "build.sh: run tools/build.sh Release first" >&2; exit 2; }
: "${DOTNET_ROOT:=$HOME/.dotnet}"; export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

mkdir -p "$WORK"; WORK="$(cd "$WORK" && pwd)"
SRC="$WORK/BTD-Mod-Helper"; GAME="$WORK/game"
[ -d "$SRC/.git" ] || git clone -q "${SOURCE:-$URL}" "$SRC"
git -C "$SRC" checkout -q --force "$COMMIT" && git -C "$SRC" clean -fdq
git -C "$SRC" apply --whitespace=nowarn "$HERE/android.patch"

# The folder layout upstream's btd6.targets expects. Upstream calls the managed folder net6; ours is net8.
mkdir -p "$GAME/MelonLoader" "$GAME/Mods" "$GAME/Plugins" "$GAME/UserLibs"
ln -sfn "$ML" "$GAME/MelonLoader/net6"
ln -sfn "$GAME_ASM" "$GAME/MelonLoader/Il2CppAssemblies"
cp "$SRC/BloonsTD6 Mod Helper/btd6.targets" "$WORK/btd6.targets"

build() { # name project extra-properties...
  local name="$1" project="$2"; shift 2
  local log="$WORK/$name.log"
  if dotnet build "$project" -c Release -p:BloonsTD6="$GAME" -p:PlatformTarget=AnyCPU -p:CI=true -p:GeneratePackageOnBuild=false -nologo -v q "$@" >"$log" 2>&1; then
    echo "PASS build $name"
  else
    echo "FAIL build $name ($log)"; grep -E 'error' "$log" | sed 's/ \[.*//' | sort -u | head -5; return 1
  fi
}
rc=0
build Btd6ModHelper "$SRC/BloonsTD6 Mod Helper/BloonsTD6 Mod Helper.csproj" -p:ModHelperTargetFramework=net8.0
# Mods use upstream's build tools. Build those once here: rebuilt as a dependency of a mod, the generator's output folder
# loses files that the same mod's compiler then needs.
if [ ${#MODS[@]} -gt 0 ]; then
  build SourceGenerators "$SRC/SourceGenerators/SourceGenerators.csproj"
  build MSBuildTasks "$SRC/MSBuildTasks/MSBuildTasks.csproj"
fi
for mod in "${MODS[@]}"; do
  # Mods import ../btd6.targets and expect ../BTD-Mod-Helper, so build a copy in that layout.
  name="$(basename "$mod")"; rm -rf "${WORK:?}/mods-src/$name"; mkdir -p "$WORK/mods-src/$name"
  tar -C "$mod" --exclude=.git --exclude=bin --exclude=obj -c . | tar -C "$WORK/mods-src/$name" -x
  ln -sfn "$WORK/btd6.targets" "$WORK/mods-src/btd6.targets"; ln -sfn "$SRC" "$WORK/mods-src/BTD-Mod-Helper"
  project="$(find "$WORK/mods-src/$name" -maxdepth 2 -name '*.csproj' | head -1)"
  [ -n "$project" ] || { echo "FAIL no project in $mod"; rc=1; continue; }
  sed -i 's/<TargetFramework>net6.0</<TargetFramework>net8.0</' "$project"
  build "$name" "$project" -p:BuildProjectReferences=false || rc=1
done
sha256sum "$GAME"/Mods/*.dll
exit $rc
