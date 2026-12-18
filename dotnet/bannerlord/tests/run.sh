#!/usr/bin/env bash
# Builds the Rainbow Analytics Bannerlord module against BUTR's reference assemblies for the oldest game
# version we support, checks the dll binds against every newer one (BindCheck), builds the example
# module, runs the tests that don't need the game, and builds the player zip:
#   dotnet/bannerlord/tests/run.sh          (OUT=dir keeps the zip)
# Needs the .NET 8 SDK, curl, unzip and zip. Bannerlord itself can't run here, so nothing in this script
# starts the game; see dotnet/bannerlord/README.md for the in-game checklist.
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
mods="$(cd "$here/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
# Oldest first: the module compiles against the first. Add each new game version as BUTR publishes it.
VERSIONS="${BANNERLORD_VERSIONS:-1.2.12.77991 1.3.15.110062 1.4.8.119303 1.5.7.125802}"
refs="$mods/.loaders"
for v in $VERSIONS; do
  dir="$refs/bannerlord-$v"
  [ -f "$dir/.done" ] && continue
  rm -rf "$dir" && mkdir -p "$dir"
  curl -fsSL --retry 3 -o "$dir/refs.nupkg" "https://api.nuget.org/v3-flatcontainer/bannerlord.referenceassemblies.core/$v/bannerlord.referenceassemblies.core.$v.nupkg"
  unzip -qo "$dir/refs.nupkg" 'ref/netstandard2.0/*' -d "$dir/unzipped"
  mv "$dir"/unzipped/ref/netstandard2.0/*.dll "$dir/" && rm -rf "$dir/unzipped" "$dir/refs.nupkg"
  touch "$dir/.done"
done
oldest="${VERSIONS%% *}"

echo "== Build (against Bannerlord $oldest)"
rm -rf "$here/RainbowAnalytics/bin"
dotnet build "$here/Source" -c Release -nologo -v quiet -clp:ErrorsOnly -p:BannerlordRef="$oldest"
win="$here/RainbowAnalytics/bin/Win64_Shipping_Client"
for f in RainbowAnalytics.Bannerlord.dll RainbowAnalytics.Mods.dll; do [ -f "$win/$f" ] || { echo "missing $f"; exit 1; }; done

echo "== Binding against every game version"
dotnet build "$mods/tests/BindCheck" -c Release -nologo -v quiet -o "$work/bindcheck" >/dev/null
for v in $VERSIONS; do dotnet "$work/bindcheck/BindCheck.dll" "$win/RainbowAnalytics.Bannerlord.dll" "$refs/bannerlord-$v"; done

echo "== Example module"
dotnet build "$here/example/ExampleRainbowMod" -c Release -nologo -v quiet -clp:ErrorsOnly
[ ! -f "$here/example/ExampleRainbowMod/bin/Win64_Shipping_Client/RainbowAnalytics.Mods.dll" ] || { echo "the example copied Rainbow's dll: modules must reference it with Private=false"; exit 1; }

echo "== Unit tests"
for v in $VERSIONS; do
  BANNERLORD_REFS="$refs/bannerlord-$v" dotnet test "$here/tests/RainbowAnalytics.Bannerlord.Tests" -nologo -v quiet
done

echo "== Player zip"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$mods/Directory.Build.props")
out="${OUT:-$work/out}"
stage="$work/zip/Modules/RainbowAnalytics"
mkdir -p "$stage" "$out"
cp "$here/RainbowAnalytics/SubModule.xml" "$mods/LICENSE.md" "$stage/"
# Steam, GOG and Epic load bin/Win64_Shipping_Client; the Xbox app / Game Pass build loads bin/Gaming.Desktop.x64_Shipping_Client
for bin in Win64_Shipping_Client Gaming.Desktop.x64_Shipping_Client; do
  mkdir -p "$stage/bin/$bin"
  cp "$win"/RainbowAnalytics.Bannerlord.{dll,pdb} "$win"/RainbowAnalytics.Mods.{dll,pdb} "$stage/bin/$bin/"
done
zip_path="$out/RainbowAnalytics-Bannerlord-$version.zip"
rm -f "$zip_path"
(cd "$work/zip" && zip -qr "$zip_path" Modules)
listing=$(unzip -Z1 "$zip_path")
for f in Modules/RainbowAnalytics/SubModule.xml Modules/RainbowAnalytics/bin/Win64_Shipping_Client/RainbowAnalytics.Bannerlord.dll \
         Modules/RainbowAnalytics/bin/Gaming.Desktop.x64_Shipping_Client/RainbowAnalytics.Mods.dll; do
  grep -qx "$f" <<<"$listing" || { echo "zip is missing $f"; exit 1; }
done
if grep -E '(TaleWorlds|0Harmony)[^/]*\.dll$' <<<"$listing"; then echo "the zip ships a game or Harmony dll"; exit 1; fi
echo "All Bannerlord checks passed ($version): $(basename "$zip_path")"
