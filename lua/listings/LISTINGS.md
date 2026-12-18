# Store listings for the Lua mod libraries

Ready to paste once the store team accounts exist. Nothing here has been published.

## Thunderstore (Balatro community) — package "RainbowAnalytics"

Upload: a zip with `manifest.json`, `icon.png` (256×256) and `README.md` from
`steamodded/thunderstore/`, plus the mod folder `RainbowAnalytics/` from
`/downloads/mods/steamodded`. `.github/workflows/mods-lua-release.yml` builds that zip on every
tag `mods-lua-v<version>` and uploads it when the `THUNDERSTORE_TOKEN` secret exists.

Before the first upload, set `dependencies` in `steamodded/thunderstore/manifest.json` to the
current Steamodded package string from its Thunderstore page (it is `<team>-<name>-<version>`).

Categories: Libraries, Tools.

Description (250 characters max, already in the manifest):
> Crash reports for Balatro mod authors. Sends nothing on its own: mods that depend on it report
> their own crashes to their own authors.

README (Thunderstore page): use `steamodded/thunderstore/README.md`.

## Steam Workshop (Garry's Mod) — "Rainbow Analytics"

Upload with `gmad` and `gmpublish` (both ship with Garry's Mod, Windows/Linux):

```sh
gmad create -folder gmod/rainbow_analytics -out rainbow_analytics.gma
gmpublish create -addon rainbow_analytics.gma -icon icon.jpg     # first time: prints the Workshop id
gmpublish update -addon rainbow_analytics.gma -id <workshop id>    # later versions
```

The icon must be a 512×512 JPG. Type: Tool. Tags: Build, Fun.

Title: Rainbow Analytics

Description:
> **Error reports for addon authors.** Addons that list Rainbow Analytics as a required item
> send the Lua errors that come from their own files to their own authors, so bugs on servers
> they've never joined get fixed.
>
> * Sends nothing on its own. Only addons that register with it report, and only their own errors.
> * Only the server sends. Client errors travel to the server over the game's networking first;
>   players' games never contact Rainbow.
> * What's sent: the error and its stack, realm, gamemode, map, game version, the list of mounted
>   Workshop addons, a player count, and a random id for the server. Never SteamIDs, names, chat,
>   server address or hostname.
> * Server owners: one console notice on first start. `rainbow_enabled 0` in server.cfg turns it
>   off, `rainbow_usage 0` keeps error reports but drops usage events.
> * Plain, readable Lua. Never downloads or runs code from the internet. (Add the public source
>   repository link here once it exists.)
>
> Addon authors: https://rainbowanalytics.gg/guides/gmod-quick-start

## Nexus Mods (Cyberpunk 2077) — "Rainbow Analytics for CET"

Nexus rules restrict files that send information unless that is crucial to the mod or staff
approve. Before uploading, the publisher emails Nexus staff with the source link and this summary:
the mod sends nothing until the player says yes in the CET overlay, only for mods that register
with it, only their own Lua errors; it never downloads code and has no obfuscation.

Upload `/downloads/mods/cet` as the main file (it is laid out from the game folder). Category:
Utilities. Requirements: Cyber Engine Tweaks, RED4ext, Codeware, Red Http Client.

Summary:
> Error reports for CET mod authors, only if you say yes. Mods that use it can send their own Lua
> errors to their authors.

Description:
> Some Cyber Engine Tweaks mods can send their Lua errors to their authors through Rainbow
> Analytics, so patch-day breakage gets fixed sooner. **Nothing is sent until you agree** in
> Rainbow's window in the CET overlay, and you can change your mind there (or in Native Settings
> UI) at any time.
>
> * Only mods that register with Rainbow can report, and only errors from their own code.
> * What's sent: the error and its stack trace, the game, CET and Codeware versions, and a random
>   id made for this install. Never your name, Steam/GOG id, saves or location.
> * Needs Red Http Client to send. Without it, nothing leaves your PC.
> * Open source, never downloads code, never updates itself.

Mod authors list it as an **optional** requirement: "Install Rainbow Analytics to send me
anonymous error reports."

## Steamodded on Nexus Mods (optional)

If Balatro mods using Rainbow are posted on Nexus Mods, ship the Steamodded package there with
`mode = "ask"` in its `config.lua` (the player is asked before anything is sent), and only after
staff approve, as above.

## Nexus Mods (Baldur's Gate 3) — "Rainbow Analytics"

Nexus staff must approve before upload (same email as the other Nexus files; it covers this one
too). Add to the summary: Script Extender's Lua can't go online, so the mod ships a small open
source helper DLL for Native Mod Loader that only sends the report files Rainbow's Lua side
writes, only to rainbowanalytics.gg, at /v2/<mod key>/events; it never downloads or runs code.
The player sees a one-time notice before the first report and can turn reports off there or with
`!rainbow off`.

Files (`lua-release.yml` attaches them to the GitHub release on each `mods-lua-v<version>` tag):
- Main file 1: `RainbowAnalytics-bg3-<version>.zip` (`RainbowAnalytics.pak` + `info.json`), the
  Script Extender library. Installs with BG3 Mod Manager or Vortex like any pak mod.
- Main file 2: `RainbowAnalytics-bg3-nativemods-<version>.zip` (`bin/NativeMods/RainbowAnalytics.dll`
  + `.ini`), the helper. Vortex mod type: "Engine Injector" (or extract into the game folder).

Category: Utilities. Requirements: Norbyte's Script Extender, Native Mod Loader (nexusmods.com/baldursgate3/mods/944).
Tags: Library, Utility.

Summary:
> Error reports for mod authors. Mods that use it send their own Lua errors to their authors, so
> patch-day breakage gets fixed sooner.

Description:
> Some Script Extender mods send their Lua errors to their authors through Rainbow Analytics. When
> one of those mods breaks (a hotfix moved something, two mods disagree about a spell), its author
> sees the error, the stack trace and your load order instead of guessing from a comment that says
> "doesn't work".
>
> * **You're told first.** The first time a mod that uses Rainbow loads, a window shows what's sent.
>   OK sends error reports from then on; "Turn them off" means nothing is ever sent. Change it any
>   time with `!rainbow on` / `!rainbow off` in the Script Extender console.
> * Only mods that register with Rainbow can report, and only errors from their own files.
> * What's sent: the error and its stack trace, the game and Script Extender versions, your load
>   order (mod names and versions), and a random id made for this install. Never your name,
>   Steam/GOG/Larian id, saves or location.
> * Two parts: the pak (the Lua library) and a small helper DLL for Native Mod Loader that does the
>   sending, because Script Extender's Lua can't go online. Without the helper, nothing leaves your
>   PC.
> * Open source (github.com/ChromaGolem/rainbow-mods), never downloads code, never updates itself.

Mod authors list it as a requirement in meta.lsx and on their Nexus page:
"Rainbow Analytics (both files): sends me your crash reports so I can fix them."

## Nexus Mods (Hogwarts Legacy) — "Rainbow Analytics for UE4SS"

Same staff email. Add: UE4SS Lua can't make web requests, so the mod includes a small open source
UE4SS C++ mod (dlls/main.dll) that only sends the report files Rainbow's Lua side writes, only to
rainbowanalytics.gg. Before the first report it shows the player a one-time Windows notice (OK /
Cancel; Cancel means nothing is ever sent).

File: `RainbowAnalytics-ue4ss-<version>.zip`, laid out as `Mods/` (UE4SS's mods folder:
`Phoenix/Binaries/Win64/Mods/`, or `Phoenix/Binaries/Win64/ue4ss/Mods/` with UE4SS 3.0's layout).
Category: Utilities. Requirements: UE4SS for Hogwarts Legacy.

Summary:
> Error reports for UE4SS mod authors. Mods that use it send their own Lua errors to their authors.

Description:
> Some UE4SS Lua mods send their Lua errors to their authors through Rainbow Analytics, so broken
> hooks after a patch get found and fixed.
>
> * **You're asked once.** Before the first report, a small window says what's sent. OK sends
>   reports from then on; Cancel means nothing is ever sent. Change it any time in
>   `Mods/RainbowAnalytics/relay/consent.txt` (on / off).
> * Only mods that register with Rainbow can report, and only errors from their own scripts.
> * What's sent: the error and its stack trace, the game and UE4SS versions, the names of your
>   UE4SS and pak mods, and a random id made for this install. Never your name, Steam/Epic id,
>   saves or location.
> * Open source (github.com/ChromaGolem/rainbow-mods), never downloads code, never updates itself.

Mod authors list it as a requirement: "Rainbow Analytics for UE4SS: sends me your error reports so
I can fix them."
