# Rainbow Analytics for Kerbal Space Program

A KSP 1.12 plugin that sends the exceptions of the mods that use it to their authors, with the KSP
version and the GameData folder list. On its own it does nothing: a mod has to register with its mod
key. Built on the shared C# mod core (`dotnet/core`); `sdk_version` is `rainbow-ksp <version>`,
`host_game` is `kerbal-space-program`, `loader` is `ksp`.

```
GameData/RainbowAnalytics/       what players install (CKAN, SpaceDock, the forum thread)
  RainbowAnalytics.version       KSP-AVC version file (CKAN reads the version from it)
  Plugins/                       built here: RainbowAnalytics.KSP.dll + RainbowAnalytics.Mods.dll
  PluginData/                    written at runtime: settings, install id, unsent reports (never shipped)
Core/                            the mod core built for net472 (see below)
Source/                          the plugin (net472, against KSP 1.12.5's stripped assemblies)
example/BetterBurnLog/           a small mod using it
RainbowAnalytics.netkan          CKAN metadata, for the NetKAN pull request
```

**Why a net472 core:** the other loaders ship the netstandard2.0 build of `RainbowAnalytics.Mods.dll`.
KSP 1.12's Mono may not have `netstandard.dll`, so here the same sources are built for .NET Framework 4.7.2
under the same assembly name and version. `tests/run.sh` checks both dlls bind against KSP 1.12.5's own
`mscorlib`, `System` and `System.Core` and name no `netstandard`.

## For mod authors

1. On rainbowanalytics.gg, add your mod (pick Kerbal Space Program) and copy its mod key (`rbm_...`).
   It can only send, so it's safe to ship.
2. Depend on it: `"depends": [ { "name": "RainbowAnalytics" } ]` in your netkan, and say so on your
   forum thread and SpaceDock page.
3. Reference `GameData/RainbowAnalytics/Plugins/RainbowAnalytics.Mods.dll` with `<Private>false</Private>`
   (or NuGet `RainbowAnalytics.Mods` with `ExcludeAssets="runtime"`), so it never ships in your mod, and
   register when your addon wakes up:
   ```csharp
   [KSPAddon(KSPAddon.Startup.Instantly, true)]
   public class BetterBurnLogAddon : MonoBehaviour
   {
       internal static RainbowMod Rainbow;
       private void Awake() => Rainbow = RainbowMod.Register(this, "rbm_your_mod_key");
   }
   ```
4. Optional: `Rainbow.Event("part_used:" + part.partInfo.name)`, `Rainbow.Breadcrumb("Staged")`, `Rainbow.Error(ex)`.

### What gets reported for your mod

KSP logs every exception a mod throws in a Unity callback (part modules, addons, UI) with its stack and
keeps running; Rainbow listens to Unity's log (`Application.logMessageReceivedThreaded`). An error is
sent to your mod when a plugin dll inside your GameData folder is in its stack, or a Harmony patch it
owns is, or the line starts with `[YourFolder]` / `[YourPluginName]` (the usual KSP log prefix).
Errors that touch no registered mod stay on the player's PC. Your mod's id is its GameData folder name;
its version comes from your `.version` file, else your dll's version.

**Development data:** a debugger attached, `developmentData = True` in the cfg, or `RAINBOW_ENVIRONMENT=development`.

## For players

- A one-time notice once loading finishes names the mods that use it, with *OK* and *Turn off*. Then
  error reports are sent automatically.
- Off switch: the Rainbow Analytics button on the Space Center (and main menu) toolbar, shown when some
  mod uses Rainbow, with *Turn off* / *Ask first*. Or `sendCrashReports = False` in
  `GameData/RainbowAnalytics/PluginData/RainbowAnalytics.cfg`. (The KSP forum's add-on rules ask for an
  in-game AppLauncher switch visible at the Space Center; this is it.)
- Sent: the error and stack trace (user names removed from paths), KSP version, GameData folders with
  versions, OS, a random id for this install. Never names, saves or craft.

## Building and tests

```bash
dotnet/ksp/tests/run.sh   # .NET 8 SDK
```
Downloads KSP 1.12.5's stripped assemblies (the zip KSPModdingLibs publishes for CI), builds the core
and plugin, binds both against KSP's own assemblies and class libraries, builds the example (and checks
it doesn't copy Rainbow's dll), runs 6 tests (settings, reading GameData and KSP-AVC files, log
prefixes, versions agree) and builds the player zip.

End-to-end, against the collector (a checkout of rainbow-analytics and a test database):
```bash
RAINBOW_APP_DIR=../rainbow-analytics dotnet/ksp/tests/e2e.sh
```
A stand-in KSP process with a GameData folder feeds Unity-format log lines through the plugin's real
GameData reading and prefix matching: the registered mod's exception and its own `[BetterBurnLog]` line
arrive (user name scrubbed), MechJeb's and the game's don't.

### Not verified yet (KSP can't run in CI)

The game was never started with this plugin. Before the first upload, on KSP 1.12.5:

- [ ] KSP loads it without errors in KSP.log (and the net472 core loads on KSP's Mono).
- [ ] Example mod with a real key: the session shows up on rainbowanalytics.gg (HTTPS from KSP's Mono works).
- [ ] An exception from the example's part module arrives with the stack; one from another mod doesn't.
- [ ] The notice shows once after loading; the toolbar button shows at the Space Center and turns it off.
- [ ] Quitting sends the session end.
- [ ] CKAN installs it from the netkan (after the NetKAN PR is merged).

Version bumps: `dotnet/Directory.Build.props` and `GameData/RainbowAnalytics/RainbowAnalytics.version` (a test checks).
Store text and owner steps: [LISTING.md](LISTING.md).
