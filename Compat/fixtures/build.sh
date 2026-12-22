#!/usr/bin/env bash
# Builds the fixture mods into .build/fixtures-bin/mods.
# GAME_REFS=<NeonDrop's generated MelonLoader/Il2CppAssemblies> also builds FixtureStructs.dll, which uses game types.
set -euo pipefail
cd "$(dirname "$0")"; : "${DOTNET_ROOT:=$HOME/.dotnet}"; export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH" DOTNET_NOLOGO=1
rm -rf ../../.build/fixtures-bin
dotnet build Helper -c Release -v q
dotnet build Dependent -c Release -v q
dotnet build Dependent -c Release -v q -p:OtherGame=true
dotnet build Https -c Release -v q
if [ -n "${GAME_REFS:-}" ]; then dotnet build NativeStructs -c Release -v q "-p:GameAssemblies=$GAME_REFS"
else echo "FixtureStructs.dll SKIPPED: GAME_REFS is not set"; fi
ls -l ../../.build/fixtures-bin/mods
