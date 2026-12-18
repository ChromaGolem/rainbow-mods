#!/usr/bin/env bash
# Builds the C# mod core and every loader adapter with warnings as errors, runs the core's unit tests,
# checks each adapter binds against every loader version it supports (BindCheck, against the loaders'
# real dlls), checks the versions agree, then builds the packages and checks what's inside them:
#   dotnet/tests/run.sh
# Needs the .NET 8 SDK, curl, unzip and python3. OUT=dir keeps the packages (the publish workflow uses it).
set -euo pipefail
mods="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
loaders="$mods/.loaders"
"$mods/tests/fetch-loaders.sh" "$loaders"

echo "== Versions"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$mods/Directory.Build.props")
for file in core/RainbowAnalyticsInfo.cs bepinex/Shared/PluginInfo.cs melonloader/RainbowAnalyticsPlugin.cs; do
  grep -q "\"$version\"" "$mods/$file" || { echo "$file doesn't say $version"; exit 1; }
done
grep -q "^## $version" "$mods/CHANGELOG.md" || { echo "CHANGELOG.md has no $version section"; exit 1; }

echo "== Build"
for project in core bepinex/BepInEx5 bepinex/BepInEx6.IL2CPP melonloader; do
  dotnet build "$mods/$project" -c Release -nologo -v quiet -o "$work/$project" >/dev/null
done

echo "== Unit tests"
dotnet test "$mods/tests/RainbowAnalytics.Mods.Tests" -nologo -v quiet

echo "== Binding against the loaders"
dotnet build "$mods/tests/BindCheck" -c Release -nologo -v quiet -o "$work/bindcheck" >/dev/null
check() { dotnet "$work/bindcheck/BindCheck.dll" "$@"; }
check "$work/bepinex/BepInEx5/RainbowAnalytics.BepInEx.dll" "$loaders/bepinex5"
check "$work/bepinex/BepInEx5/RainbowAnalytics.BepInEx.dll" "$loaders/bepinex5-oldest"
check "$work/bepinex/BepInEx6.IL2CPP/RainbowAnalytics.BepInEx.dll" "$loaders/bepinex6-il2cpp"
for ml in "$loaders"/melonloader-*; do
  check "$work/melonloader/RainbowAnalytics.MelonLoader.dll" "$ml/net35"
  check "$work/melonloader/RainbowAnalytics.MelonLoader.dll" "$ml/net6"
done
# The core runs inside every loader, so it may name nothing but the BCL
python3 - "$work/core/RainbowAnalytics.Mods.dll" <<'PY'
import re, sys
data = open(sys.argv[1], "rb").read()
for name in (b"BepInEx", b"MelonLoader", b"UnityEngine", b"0Harmony", b"System.Net.Http"):
    if re.search(rb"\x00" + re.escape(name) + rb"\x00", data):
        sys.exit("the core references %s" % name.decode())
print("the core references no loader, Unity, Harmony or System.Net.Http")
PY

echo "== Packages"
OUT="${OUT:-$work/out}" "$mods/package/build.sh"
out="${OUT:-$work/out}"
has() { unzip -Z1 "$1" | grep -qx "$2" || { echo "$1 is missing $2"; exit 1; }; }
for zip in "$out"/thunderstore/*.zip; do
  for f in manifest.json icon.png README.md CHANGELOG.md; do has "$zip" "$f"; done
  unzip -p "$zip" manifest.json | python3 -c "import json,sys; m=json.load(sys.stdin); assert m['version_number']=='$version' and len(m['description'])<=250 and m['dependencies'], m"
done
has "$out/thunderstore/lethal-company.zip" RainbowAnalytics.BepInEx.dll
has "$out/thunderstore/lethal-company.zip" RainbowAnalytics.Mods.dll
has "$out/thunderstore/schedule-i.zip" Plugins/RainbowAnalytics.MelonLoader.dll
has "$out/thunderstore/schedule-i.zip" UserLibs/RainbowAnalytics.Mods.dll
has "$out/nexus/RainbowAnalytics-BepInEx5.zip" BepInEx/plugins/RainbowAnalytics/RainbowAnalytics.BepInEx.dll
has "$out/nexus/RainbowAnalytics-MelonLoader.zip" UserLibs/RainbowAnalytics.Mods.dll
# Neither the loaders' nor Unity's dlls may ship with ours
for zip in "$out"/thunderstore/*.zip "$out"/nexus/*.zip; do
  if unzip -Z1 "$zip" | grep -E '(BepInEx|MelonLoader|UnityEngine|0Harmony)[^/]*\.dll$' | grep -v RainbowAnalytics; then echo "$zip ships a loader dll"; exit 1; fi
done
has "$out/nuget/RainbowAnalytics.Mods.$version.nupkg" lib/netstandard2.0/RainbowAnalytics.Mods.dll
has "$out/nuget/RainbowAnalytics.Mods.$version.nupkg" lib/netstandard2.0/RainbowAnalytics.Mods.xml
echo "All C# mod library checks passed ($version)"
