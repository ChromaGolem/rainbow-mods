#!/usr/bin/env bash
# Copies the shared client core from a checkout of Chroma Golem's main repository:
#   dotnet/vendor/sync.sh /path/to/rainbow-analytics
# Takes the checkout as it is on disk and records its HEAD commit in UPSTREAM.
set -euo pipefail
app="${1:?usage: dotnet/vendor/sync.sh /path/to/rainbow-analytics}"
here="$(cd "$(dirname "$0")" && pwd)"
[ -d "$app/sdk/unity/Runtime/Core" ] || { echo "$app has no sdk/unity/Runtime/Core"; exit 1; }
rm -f "$here"/unity-core/*.cs
cp "$app"/sdk/unity/Runtime/Core/*.cs "$here/unity-core/"
cp "$app/sdk/dotnet/src/RainbowAnalytics/DotnetPlatform.cs" "$here/dotnet/DotnetPlatform.cs"
git -C "$app" rev-parse HEAD >"$here/UPSTREAM"
echo "copied the core from $(cat "$here/UPSTREAM")"
