#!/usr/bin/env bash
# Builds the fixture mods into .build/fixtures-bin/mods.
set -euo pipefail
cd "$(dirname "$0")"; : "${DOTNET_ROOT:=$HOME/.dotnet}"; export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH" DOTNET_NOLOGO=1
rm -rf ../../.build/fixtures-bin
dotnet build Helper -c Release -v q
dotnet build Dependent -c Release -v q
dotnet build Dependent -c Release -v q -p:OtherGame=true
ls -l ../../.build/fixtures-bin/mods
