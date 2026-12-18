# Rainbow Analytics mod libraries

Crash reports and usage stats for game mods, sent to the mod's own author on
[Rainbow Analytics](https://rainbowanalytics.gg). Each library here is a small **library mod**
that players install once and every mod that uses it shares, the way R2API, LethalLib or Fabric
API work: one notice for the player, one off switch, one install id, and one place that decides
which mod an error belongs to.

Everything is open source (MIT), so players, mod site staff and authors can read exactly what is
sent. Nothing is sent unless a mod the player installed registers with Rainbow, errors reach a mod
only when that mod's code is in the stack, and players can always turn it off. The rules every
library follows, and the wire protocol, are in [docs/contract.md](docs/contract.md).

## Libraries

| Folder | Language | Loaders and games | Players get it from |
| --- | --- | --- | --- |
| [`dotnet/`](dotnet/README.md) | C# | BepInEx 5 and 6 (Lethal Company, R.E.P.O., Risk of Rain 2, Valheim, PEAK, Silksong, ...), MelonLoader (Schedule I, ...) | Thunderstore, Nexus Mods |
| [`dotnet/smapi/`](dotnet/smapi/README.md) | C# | SMAPI (Stardew Valley) | Nexus Mods, ModDrop |
| [`dotnet/rimworld/`](dotnet/rimworld/README.md) | C# | RimWorld 1.5 to 1.7 | Steam Workshop |
| [`dotnet/tmodloader/`](dotnet/tmodloader/README.md) | C# | tModLoader (Terraria) | Steam Workshop |
| [`dotnet/bannerlord/`](dotnet/bannerlord/README.md) | C# | Mount & Blade II: Bannerlord 1.2.12 to 1.5.x | Nexus Mods, Steam Workshop |
| [`dotnet/ksp/`](dotnet/ksp/README.md) | C# | Kerbal Space Program 1.12 | CKAN, SpaceDock, KSP Forum |
| [`java/`](java/README.md) | Java | Fabric and NeoForge (Minecraft), Hytale (beta) | Modrinth, CurseForge |
| [`lua/`](lua/README.md) | Lua | Steamodded (Balatro), Garry's Mod, Cyber Engine Tweaks (Cyberpunk 2077) | Thunderstore, Steam Workshop, Nexus Mods |
| [`python/`](python/README.md) | Python | The Sims 4 script mods (`.ts4script`), with its own TLS 1.3 client (the game's Python has no `ssl`) | CurseForge, Nexus Mods |
| [`native-uploader/`](native-uploader/README.md) | Go + C | Crash reporting through SKSE (Skyrim SE/LE), F4SE (Fallout 4), SFSE (Starfield), NVSE (New Vegas), FOSE (Fallout 3), xOBSE/OBSE64 (Oblivion, Remastered), RED4ext (Cyberpunk 2077) | Nexus Mods |

Each folder has its own README (for mod authors and for players), CHANGELOG, and the store
listing text (`LISTING.md`, or `lua/listings/LISTINGS.md`). None of these libraries has been run
inside a real game yet; each README lists the in-game checks still to do.

Mod authors: add your mod on rainbowanalytics.gg (a mod is a game there), copy its mod key
(`rbm_...`, which can only send), and follow your loader's README.

## Layout

```
docs/contract.md           shared rules + wire protocol
dotnet/                    C# mod core (core/), BepInEx (bepinex/), MelonLoader (melonloader/),
                           SMAPI (smapi/), RimWorld (rimworld/), tModLoader (tmodloader/),
                           Bannerlord (bannerlord/), KSP (ksp/),
                           tests/, package/ (store packages), vendor/ (shared client core)
java/                      Gradle build: core/, fabric/, neoforge/, hytale/
lua/                       core/rainbow_core.lua copied into steamodded/, gmod/, cet/ by build.sh
python/                    The Sims 4 library (src/rainbow_analytics), tools/build.py -> .ts4script
native-uploader/           RainbowCrashReporter (Go) + the script extender / RED4ext plugin (C)
.github/workflows/         CI and one release workflow per stack
```

`dotnet/vendor/` holds an exact copy of the engine-free client core that the Rainbow Unity package
and .NET SDK also use; see [dotnet/vendor/README.md](dotnet/vendor/README.md) for how it is updated.

## Tests

| Stack | Unit tests and builds | Needs |
| --- | --- | --- |
| C# core, BepInEx, MelonLoader | `dotnet/tests/run.sh` | .NET 8 SDK |
| SMAPI, RimWorld, tModLoader | `dotnet/smapi/tests/run.sh`, `dotnet/rimworld/tests/run.sh`, `dotnet/tmodloader/tests/run.sh` | .NET 6 runtime, .NET 8 and 10 SDKs |
| Bannerlord, KSP | `dotnet/bannerlord/tests/run.sh`, `dotnet/ksp/tests/run.sh` | .NET 8 SDK |
| Java | `java/gradlew -p java :core:test`, then `-p java/fabric build` (and neoforge, hytale) | JDK 25 |
| Lua | `lua/tests/run.sh` | LuaJIT (and Lua 5.1 if installed) |
| Python (The Sims 4) | `PYTHON37=... python/tests/run.sh` | Python 3.7 (the game's) and openssl |
| Native | `cd native-uploader && go test ./... && plugin/test/run.sh /tmp/plugin-test` | Go, MinGW-w64 |

Each stack also has an end-to-end test (`*/tests/e2e.sh`, `dotnet/tmodloader/tests/e2e.sh`) that
sends real events and crashes to the Rainbow collector and checks what was stored. The collector
is a Rails app in Chroma Golem's private repository, so these run where it is checked out:

    RAINBOW_APP_DIR=/path/to/rainbow-analytics RAILS_ENV=test DATABASE_URL=postgres://... lua/tests/e2e.sh

CI runs every unit test and build on each pull request. It runs the end-to-end tests too when the
`RAINBOW_APP_TOKEN` secret (read access to the collector's repository) is set, and the collector's
own CI runs them against this repository on every change there.

## Releases

Each stack has its own version and release workflow; bumping the version on `main` builds the
packages, tags the release and attaches the files players install.

| Stack | Bump | Tag | Workflow | Publishes when these secrets exist |
| --- | --- | --- | --- | --- |
| C# core, BepInEx, MelonLoader | `dotnet/Directory.Build.props` (and the files `dotnet/tests/run.sh` checks) | `mods-dotnet-v*` | `dotnet-publish.yml` | `NUGET_API_KEY`; `THUNDERSTORE_TOKEN` + variable `THUNDERSTORE_TEAM` |
| SMAPI, RimWorld, tModLoader | the same, plus each mod's manifest | `mods-csharp-v*` | `dotnet-adapters-release.yml` | `STEAM_CONFIG_VDF`, `STEAM_USERNAME`, `RIMWORLD_WORKSHOP_ID` (RimWorld Workshop) |
| Bannerlord, KSP | `dotnet/Directory.Build.props`, Bannerlord `SubModule.xml` + `RainbowCommands.cs`, KSP `.version` | `bannerlord-v*`, `ksp-v*` (GitHub releases with the zips; CKAN reads `ksp-v`) | `dotnet-bannerlord-ksp-release.yml` | none (Nexus, Workshop, SpaceDock by hand) |
| Lua | every place `lua/CHANGELOG.md` lists | `mods-lua-v*` | `lua-release.yml` | `THUNDERSTORE_TOKEN` (Balatro) |
| Python (The Sims 4) | `python/src/rainbow_analytics/__init__.py` + `game.py` | `mods-python-v*` | `python-release.yml` | none (CurseForge and Nexus uploads are by hand, `python/LISTING.md`) |
| Native | `native-uploader/internal/report/event.go` + `plugin/rainbow_plugin.c` | `native-uploader-v*` | `native-uploader-release.yml` | none (Nexus uploads are by hand) |
| Java | `java/VERSION` + `Core.VERSION` | | CI artifact | Modrinth/CurseForge uploads are by hand for now (`java/LISTING.md`) |

Without the secrets, a release still builds every package and keeps it as the run's artifact.
Nexus Mods and the tModLoader Workshop have no upload API we can use from CI.

## License

[MIT](LICENSE.md), Copyright (c) 2026 Chroma Golem Inc.
