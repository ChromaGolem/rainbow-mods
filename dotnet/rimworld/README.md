# Rainbow Analytics for RimWorld

A RimWorld mod that sends the red errors of the mods that use it to their authors, with the game
version and the active mod list. On its own it does nothing: a mod has to register with its mod
key. Built on the shared C# mod core (`dotnet/core`); `sdk_version` is `rainbow-rimworld <version>`.

Layout, as RimWorld library mods ship it:

```
RainbowAnalytics/            the mod folder uploaded to the Workshop
  About/About.xml            packageId ChromaGolem.RainbowAnalytics, supports 1.5, 1.6, 1.7
  loadFolders.xml            1.5/, 1.6/, 1.7/ each with its own Assemblies/
  Languages/English/Keyed/   every player-facing string
Source/                      the C# project (built per version; kept outside the mod folder)
example/BetterBeds/          a small mod using it
```

## For mod authors

1. On rainbowanalytics.gg, add your mod (pick RimWorld) and copy its mod key (`rbm_...`). It can only
   send, so it's safe to ship.
2. About.xml:
   ```xml
   <modDependencies>
     <li>
       <packageId>ChromaGolem.RainbowAnalytics</packageId>
       <displayName>Rainbow Analytics</displayName>
     </li>
   </modDependencies>
   <loadAfter><li>ChromaGolem.RainbowAnalytics</li></loadAfter>
   ```
3. Reference `RainbowAnalytics.Mods.dll` from Rainbow's `1.6/Assemblies` (or your version) with
   `<Private>false</Private>` so it never ships in your mod, and register in your Mod constructor:
   ```csharp
   public class BetterBedsMod : Mod
   {
       public static RainbowMod Rainbow;
       public BetterBedsMod(ModContentPack content) : base(content)
       {
           Rainbow = RainbowMod.Register(this, "rbm_your_mod_key");
       }
   }
   ```
4. Optional: `Rainbow.Event("setting:double_comfort", 1)`, `Rainbow.Breadcrumb("Opened the bed menu")`,
   `Rainbow.Error(ex)`.

### What gets reported for your mod

Every red error goes to Unity's log with the stack that logged it, and Rainbow listens there
(`Application.logMessageReceivedThreaded`; no Harmony needed). The core keeps an error for your mod when:

- your assembly is in the stack, or a Harmony patch your mod owns is (patched methods show up as
  `DMD<...>` / `_Patch1` frames), or
- the text names your mod: a failed patch operation starts with `[Your Mod Name]` and gives
  `file: .../YourMod/Patches/x.xml`.

Unresolved def cross-references name no mod, so they aren't reported. Errors that touch no
registered mod stay on the player's PC.

**Development data:** a debugger attached, `RAINBOW_ENVIRONMENT=development`, or an active mod in
the game's local `Mods/` folder (not the Workshop) that contains a `.csproj`: how RimWorld mods are
developed. Dev mode alone doesn't count, because players turn it on to debug.

## For players

- Steam Workshop build (default): a one-time notice on the main menu, crash reports on.
- Nexus build (`-p:RainbowDistribution=nexus`): asks first; on an error, a dialog offers *Send it*,
  *Always send* or *Don't send*.
- Options > Mod settings > Rainbow Analytics: crash reports, usage counts, ask before sending, and
  which active mods use Rainbow.
- Sent: the error and stack trace (user names removed from paths), RimWorld version, active mods and
  versions, a random id for this install (in RimWorld's save data folder, `RainbowAnalytics/`). Never
  your name, Steam account, saves or colony.

## Building and tests

```bash
dotnet/rimworld/tests/run.sh   # .NET 8 and .NET 10 SDKs
```
Builds 1.5 and 1.6 (.NET Framework 4.7.2) and 1.7 (.NET 10, RimWorld's new runtime) against
`Krafs.Rimworld.Ref` (the game's public API as reference assemblies), the Nexus variant and the
example, then 5 tests: About.xml/loadFolders/csproj versions agree, every translation key used exists
(and none is unused), the dev-machine rule, patch-error attribution.

### Not verified yet (RimWorld can't run in CI)

The game was never started with this mod. Before the first Workshop upload, on 1.6 and on 1.7:

- [ ] The mod loads without errors; Mod settings shows the page and saves it.
- [ ] Example mod with a real key: the session shows up on rainbowanalytics.gg.
- [ ] A `Log.Error` from the example arrives with the stack; one from another mod doesn't.
- [ ] A broken XML patch in the example's Patches/ arrives as the example's error.
- [ ] Notice dialog shows once on the main menu; never during loading.
- [ ] Quitting from the main menu sends the session end.
- [ ] 1.5 still loads (its folder is built against 1.5's reference assemblies).

Version bumps: `dotnet/Directory.Build.props` and `About/About.xml` `modVersion` (a test checks).
Store text: [LISTING.md](LISTING.md).
