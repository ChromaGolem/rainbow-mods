# Rainbow Analytics for C# mods (BepInEx, MelonLoader, and the core for SMAPI, RimWorld, tModLoader)

Error reports and analytics for game mods. One shared **library mod** per game install that other mods
depend on (like LethalLib or R2API), never a copy bundled into each mod: one notice, one off switch, one
install id, one place that decides whose error is whose. The contract every mod stack shares is in the
repository's [docs/contract.md](../docs/contract.md); this folder is the C# side.

| What | Where | Players get it from | Mod authors use |
| --- | --- | --- | --- |
| `RainbowAnalytics.Mods`: the core (author API, attribution, consent, sending) | `core/` | inside every library mod below | NuGet `RainbowAnalytics.Mods`, compile-only |
| BepInEx 5 plugin (Unity Mono games) | `bepinex/BepInEx5` + `bepinex/Shared` | Thunderstore, Nexus | `[BepInDependency("gg.rainbowanalytics")]` |
| BepInEx 6 plugin (IL2CPP games, `BepInEx.Unity.IL2CPP`) | `bepinex/BepInEx6.IL2CPP` + `bepinex/Shared` | Thunderstore, Nexus | the same |
| MelonLoader plugin (0.6.1+, Mono and IL2CPP in one dll) | `melonloader/` | Thunderstore, Nexus | reference `UserLibs/RainbowAnalytics.Mods.dll` |
| SMAPI, RimWorld, tModLoader adapters | `smapi/`, `rimworld/`, `tmodloader/` | their own sites | the same core API |
| Bannerlord module | `bannerlord/` | Nexus, Steam Workshop | SubModule.xml DependedModule `RainbowAnalytics` |
| KSP plugin (net472 core build in `ksp/Core`) | `ksp/` | CKAN, SpaceDock | reference `GameData/RainbowAnalytics/Plugins/RainbowAnalytics.Mods.dll` |

`unity-shared/UnityHooks.cs` reaches Unity's `Application` (version, data folder, log, quitting) by
reflection, so one dll works with Mono's real UnityEngine and with Il2CppInterop's generated one.

## For mod authors

```csharp
using RainbowAnalytics.Mods;

[BepInPlugin("you.scrapmagnet", "ScrapMagnet", "1.2.0")]
[BepInDependency("gg.rainbowanalytics")]
public class Plugin : BaseUnityPlugin
{
    internal static RainbowMod rainbow;

    private void Awake()
    {
        rainbow = RainbowMod.Register(this, "rbm_your_mod_key");     // the key from your mod's settings
        rainbow.Event("config:magnet_range", MagnetRange.Value);
    }
}
```

MelonLoader is the same with `this` being your `MelonMod`. Also: `rainbow.Progression(ProgressionStatus.Complete,
"moon", "titan", score: 3)`, `rainbow.Error(exception)`, `rainbow.Breadcrumb("Opened the shop")`,
`rainbow.SetDimension(1, "co-op")`, `RainbowMod.For(this)` anywhere later. Every call is safe from any thread
and never throws.

**Errors you don't report yourself are found for you**, but only yours: an error is sent to your mod when a
stack frame is in your assembly, when a method in the stack carries a Harmony patch you own (by your patch
methods' assembly or your Harmony id), or when you logged it through your own logger. An error that touches no
registered mod never leaves the player's PC. Each distinct error is sent once per session, up to 25.

**Optional dependency**: code that names `RainbowMod` can't load when the library isn't installed, so check the
loader first and call a separate method:

```csharp
if (Chainloader.PluginInfos.ContainsKey("gg.rainbowanalytics")) RegisterRainbow();   // BepInEx
[MethodImpl(MethodImplOptions.NoInlining)] private void RegisterRainbow() => rainbow = RainbowMod.Register(this, "rbm_...");
```

**Development data**: set `DevelopmentData = true` in the library's config on your own machine (or the
`RAINBOW_DEVELOPMENT=1` environment variable, or run under a debugger) and your test runs stay out of your
mod's reports.

## What players get

Every event carries the host game and its version, the loader and its version, the mod's version (as the
build), a hash of the loaded mod list, and a random install id made on the player's PC and shared by every
Rainbow mod in that game; session starts carry the mod list itself (public ids and versions). Nothing else
about the player: no Steam id, no hardware details beyond the OS, no frame-rate sampling, and user names are
scrubbed from paths in stack traces. The install id lives in the game's own data folder (Unity's
`persistentDataPath`), not the config folder, which r2modman shares in profile codes.

- **Notice mode** (default, Thunderstore): sending starts at once; 5 seconds after launch a one-time notice names
  the mods (an in-game window with OK / Turn off on BepInEx 5, the console and log elsewhere). The notice shows
  again only when a new Rainbow mod is installed.
- **Ask mode** (`Mode = Ask`, and the default of the Nexus builds): nothing at all is sent until the player says
  yes. BepInEx 5 asks in game (Don't send / Send / Always send); IL2CPP BepInEx and MelonLoader can't draw a
  prompt, so they send nothing and say in the console how to switch to notice mode.
- **Off**: BepInEx `[Error reports] Enabled = false` in `BepInEx/config/gg.rainbowanalytics.cfg`;
  MelonLoader `[RainbowAnalytics] ErrorReports = false` in `UserData/MelonPreferences.cfg`. `UsageEvents = false`
  keeps error reports and drops the mods' own events. Switching off mid-game drops what was queued.

Sessions go with error reports (they give the crash-free rate), not with usage events.

## How each loader's modders expect this to work

- **BepInEx / Thunderstore**: libraries are plugins with a GUID that others name in `[BepInDependency]` and in
  `manifest.json` dependencies, so r2modman/Gale install them automatically (LethalLib, R2API, CSync). Settings
  live in `BepInEx/config/<guid>.cfg` with descriptions, editable in mod managers' config editors and BepInEx
  ConfigurationManager. Errors reach us through a BepInEx log listener, which already hears Unity's log with
  exception stack traces (on by default as `[Logging] UnityLogListening`), plugins' `Logger.LogError` and
  Chainloader's load failures. Thunderstore packages are per community, each depending on that community's
  BepInExPack (`package/communities.json`).
- **BepInEx 6 IL2CPP**: plugins are `BasePlugin`s on .NET 6. The adapter is the same code with `#if BEPINEX6`;
  managed exceptions from IL2CPP trampolines reach the log listener with their stacks.
- **MelonLoader**: shared libraries go in `UserLibs/` and early code in `Plugins/`; settings are
  MelonPreferences categories. Errors come from `MelonLogger.ErrorCallbackHandler` (a melon's callbacks that
  threw, with its name as the source) and Unity's own log (`logMessageReceivedThreaded`, hooked by reflection on
  Mono and through Il2CppInterop's delegate conversion on IL2CPP). It compiles against MelonLoader 0.6.1 and
  reads `BuildInfo.Version` at run time.
- **Sending**: `HttpWebRequest` (System.dll) because many Unity games strip `System.Net.Http.dll`; a background
  thread ticks every 250 ms, batches every 8 seconds, keeps unsent events in a file per mod, and gives the last
  batch up to 2 seconds in all at quit. Server rate limits (`200` with `rate_limited`) pause sending without
  resending. `RainbowModCore.Shutdown()` lets go of everything for loaders that unload mods (tModLoader).

## Status: beta until run in a real game

None of this has run inside a real game yet: there's no Unity game in CI. What is checked:

- `tests/run.sh`: builds everything with warnings as errors; 30 NUnit tests of the core against a local
  collector, with real Harmony patches for attribution; **BindCheck** confirms every type, method and field each
  adapter uses exists with the same signature in the real loader dlls (BepInEx 5.4.21.0 and 5.4.23.2, BepInEx
  6.0.0-pre.2 IL2CPP, MelonLoader 0.6.1 and 0.7.1, both their net35 and net6 builds); the core references no
  loader, Unity, Harmony or System.Net.Http; package layouts and manifests.
- `tests/e2e.sh`: a stand-in game process with a host, two mods and a Harmony patch sends through
  `bin/rails server` in notice and ask modes; `e2e/e2e_check.rb` checks what was stored (context fields, mod
  list, attribution, path scrubbing, no usage before consent in ask mode).

CI runs both in the `mods_dotnet` job. Before calling a loader available, run this once per loader:

1. Install the loader and the package from `package/build.sh` (thunderstore zip through r2modman's "Import
   local mod", or the nexus zip by hand), plus a test mod that registers with a test mod key and throws in
   `Update` after 20 seconds (and one that Harmony-patches a game method and throws in the patch).
2. Launch: the log shows `[Rainbow Analytics] rainbow-<loader> 0.1.0 ready for <game>`, then the notice
   after 5 seconds (BepInEx 5: an in-game window).
3. The mod's Live events show the session start with `host_game_version`, `loader_version` and the mod list;
   the error arrives with the stack and `rainbow_attributed_by`; quitting sends the session end.
4. Set `Enabled = false`, relaunch, throw again: nothing arrives.

## Releasing and owner steps

Bump the version (see `Directory.Build.props`) and merge: `.github/workflows/mods-dotnet-publish.yml` builds,
tests, packages and tags `mods-dotnet-v<version>`, and publishes only where a secret allows it:

1. **NuGet** (`RainbowAnalytics.Mods`): the existing `NUGET_API_KEY` secret, with the key's glob covering
   `RainbowAnalytics*`.
2. **Thunderstore**: create the team, add a service account (Team settings, Service Accounts), save its token as
   the `THUNDERSTORE_TOKEN` secret and the team name as the `THUNDERSTORE_TEAM` repository variable. Check each
   community's BepInExPack/MelonLoader dependency string in `package/communities.json` and set `verified: true`
   (the pack names for lethal-company, riskofrain2 and valheim were checked by search, not their newest
   versions; repo, peak, hollow-knight-silksong and schedule-i weren't checked).
   The package name is `RainbowAnalytics`, so authors' dependency string is `<Team>-RainbowAnalytics-0.1.0`.
3. **Nexus Mods**: files that send data need staff approval. Email them the source link and the ask-mode
   build (`nexus/*.zip` from the run's artifact: nothing is sent until the player says yes), then upload by hand
   with the listing text below.

### Nexus listing text

> **Rainbow Analytics (library)** — Needed by mods that send their authors error reports. On its own it does
> nothing. Nothing is sent until you say yes. On BepInEx 5 games, when a mod that uses it hits an error in its
> own code, you're asked in game whether to send the report to that mod's author; on MelonLoader and IL2CPP
> games, set Mode to Notice in the config to allow reports. A report has the error and stack trace, the game, loader and
> mod versions, your mod list, your OS and a random install id; no names, Steam ids or saves. Open source:
> github.com/ChromaGolem/rainbow-mods/tree/main/dotnet. Install: unzip into the game folder
> (BepInEx) or into the MelonLoader game folder (Plugins/ and UserLibs/).
