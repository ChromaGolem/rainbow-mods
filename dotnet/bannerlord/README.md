# Rainbow Analytics for Mount & Blade II: Bannerlord

A Bannerlord module that sends the crashes and errors of the modules that use it to their authors,
with the game version and the module list. On its own it does nothing: a module has to register with
its mod key. Built on the shared C# mod core (`dotnet/core`); `sdk_version` is `rainbow-bannerlord <version>`,
`host_game` is `bannerlord`, `loader` is `bannerlord` (or `blse` when the game runs through BLSE).

```
RainbowAnalytics/            the module folder (Modules/RainbowAnalytics in the player's game)
  SubModule.xml              Id RainbowAnalytics, Harmony an optional dependency
  bin/Win64_Shipping_Client/ built here; the zip also fills bin/Gaming.Desktop.x64_Shipping_Client (Xbox / Game Pass)
Source/                      the C# project (netstandard2.0, against BUTR's Bannerlord.ReferenceAssemblies)
example/ExampleRainbowMod/   a small module using it
```

## For mod authors

1. On rainbowanalytics.gg, add your mod (pick Mount & Blade II: Bannerlord) and copy its mod key (`rbm_...`).
   It can only send, so it's safe to ship.
2. SubModule.xml:
   ```xml
   <DependedModules>
     <DependedModule Id="RainbowAnalytics" DependentVersion="v0.1.0" />
   </DependedModules>
   <DependedModuleMetadatas>
     <DependedModuleMetadata id="RainbowAnalytics" order="LoadBeforeThis" version="v0.1.0" />
   </DependedModuleMetadatas>
   ```
   and list Rainbow Analytics as a Requirement on Nexus / a required item on the Workshop.
3. Reference the NuGet package `RainbowAnalytics.Mods` with `ExcludeAssets="runtime"` (or
   `Modules/RainbowAnalytics/bin/Win64_Shipping_Client/RainbowAnalytics.Mods.dll` with `Private=false`), so it
   never ships in your module, and register in `OnSubModuleLoad`:
   ```csharp
   public class SubModule : MBSubModuleBase
   {
       internal static RainbowMod Rainbow;
       protected override void OnSubModuleLoad()
       {
           base.OnSubModuleLoad();
           Rainbow = RainbowMod.Register(this, "rbm_your_mod_key");
       }
   }
   ```
4. Optional: `Rainbow.Event("game_start:campaign")`, `Rainbow.Breadcrumb("Opened the smithy")`, `Rainbow.Error(ex)`.

### What gets reported for your module

In Bannerlord an exception that escapes into the engine is a crash: the game shows its crash window
(or BLSE / ButterLib's exception window) and closes. Rainbow puts a Harmony **finalizer** on the
engine's entry points into C# (`TaleWorlds.DotNet.Managed.ApplicationTick`, `ApplicationTickLight`,
`TaleWorlds.Engine.ManagedScriptHolder.TickComponents*`), sees the exception, and passes it on
unchanged, so the game and other exception tools behave exactly as before. It then sends the report
right away (up to 2.5 seconds), because the process is about to end. AppDomain's unhandled-exception
event is watched too.

A crash is sent to your module when your assembly is in its stack (any dll under your module's
folder, or named by your SubModule.xml), or a Harmony patch you own is. Crashes in the game or other
modules stay on the player's PC. Harmony is found by reflection (`Bannerlord.Harmony` is an optional
dependency); without it only unhandled exceptions are reported.

**Development data:** a debugger attached (how most modules are debugged), `DevelopmentData=true` in
the ini (or `rainbow.development on` in the console), or `RAINBOW_ENVIRONMENT=development`.

## For players

- A one-time notice on the main menu names the modules that use it, with *OK* and *Turn off*. Then
  crash reports are sent automatically.
- Off switch: `Documents\Mount and Blade II Bannerlord\Configs\RainbowAnalytics\RainbowAnalytics.ini`
  (`SendCrashReports=false`), or the console (Alt + ~): `rainbow.off`, `rainbow.on`, `rainbow.status`,
  `rainbow.ask on` (ask before each report; crashes the game doesn't survive can't be asked about, so
  those aren't sent in ask mode), `rainbow.usage off`.
- Sent: the exception and stack trace (user names removed from paths), game version, the module list
  with versions, OS, a random id for this install (in the same Configs folder). Never names, Steam ids
  or saves.

## Building and tests

```bash
dotnet/bannerlord/tests/run.sh   # .NET 8 SDK
```
Builds against the reference assemblies for 1.2.12, checks the dll binds against 1.2.12, 1.3.15, 1.4.8
and 1.5.7 (BindCheck: every type, method and field it uses exists with the same signature), builds the
example (and checks it doesn't copy Rainbow's dll), runs 8 tests per game version (settings, module
matching, the crash hooks with real Harmony, the entry-point names exist in that version's assemblies,
SubModule.xml matches the dll and version), and builds the player zip.

End-to-end, against the collector (a checkout of rainbow-analytics and a test database):
```bash
RAINBOW_APP_DIR=../rainbow-analytics dotnet/bannerlord/tests/e2e.sh
```
A stand-in game process with the module's real settings, module matching and Harmony crash hooks on a
stand-in engine tick crashes twice: through the registered module's code (must arrive as a critical
error with its breadcrumb, sent before the process exits) and through the game's own code (must not be sent).

### Not verified yet (Bannerlord can't run in CI)

The game was never started with this module. Before the first Nexus / Workshop upload:

- [ ] The launcher (and BLSE / BUTR's launcher) shows it, sorts it after Harmony, and the game loads.
- [ ] Example module with a real key: the session shows up on rainbowanalytics.gg.
- [ ] A crash thrown from the example's campaign behavior arrives before the game closes; a crash
      from a module that doesn't use Rainbow doesn't.
- [ ] Same with BLSE's exception interceptor and ButterLib's Better Exception Window installed.
- [ ] The notice shows once on the main menu; *Turn off* writes `SendCrashReports=false`.
- [ ] `rainbow.status` / `rainbow.off` work in the console.
- [ ] The Xbox app (Game Pass) build loads it from `bin/Gaming.Desktop.x64_Shipping_Client`.

Version bumps: `dotnet/Directory.Build.props`, `RainbowAnalytics/SubModule.xml` and
`RainbowCommands.cs` (a test checks). Store text and owner steps: [LISTING.md](LISTING.md).
