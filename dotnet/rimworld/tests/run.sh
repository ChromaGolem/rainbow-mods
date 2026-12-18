#!/usr/bin/env bash
# Builds the Rainbow Analytics RimWorld mod for every supported RimWorld version (1.5 and 1.6 on
# .NET Framework 4.7.2, 1.7 on .NET 10) against Krafs.Rimworld.Ref, the game's public API as
# reference assemblies, builds the example mod, and runs the checks that don't need the game:
#   dotnet/rimworld/tests/run.sh
# Needs the .NET 8 and .NET 10 SDKs. RimWorld itself can't run here, so nothing in this script
# starts the game; see dotnet/rimworld/README.md for the in-game checklist.
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"

for version in 1.5 1.6 1.7; do
  echo "== RimWorld $version"
  dotnet build "$here/Source" -c Release -nologo -v quiet -clp:ErrorsOnly -p:RimWorldVersion="$version"
  for dll in RainbowAnalytics.RimWorld.dll RainbowAnalytics.Mods.dll; do
    [ -f "$here/RainbowAnalytics/$version/Assemblies/$dll" ] || { echo "missing $version/Assemblies/$dll"; exit 1; }
  done
done

echo "== Nexus build (asks first)"
dotnet build "$here/Source" -c Release -nologo -v quiet -clp:ErrorsOnly -p:RimWorldVersion=1.6 -p:RainbowDistribution=nexus -o "$(mktemp -d)"

echo "== Example mod"
dotnet build "$here/example/BetterBeds/Source" -c Release -nologo -v quiet -clp:ErrorsOnly
[ ! -f "$here/example/BetterBeds/1.6/Assemblies/RainbowAnalytics.Mods.dll" ] || { echo "the example mod copied Rainbow's dll: mods must reference it with Private=false"; exit 1; }

echo "== Unit tests"
dotnet test "$here/tests/RainbowAnalytics.RimWorld.Tests" -nologo -v quiet
