# Rainbow Analytics for Stardew Valley (SMAPI)

A SMAPI mod that sends the errors of the Stardew mods that use it to their authors, with the game
and SMAPI versions and the farm's mod list. On its own it does nothing: a mod has to register with
its mod key, and the player has to allow it.

Built on the shared C# mod core (`dotnet/core`). `sdk_version` is `rainbow-smapi <version>`.

## For mod authors

1. On rainbowanalytics.gg, add your mod (pick Stardew Valley) and copy its mod key (`rbm_...`).
   The key can only send, so it's safe in your released mod.
2. Add Rainbow as an **optional** dependency, so your mod works the same for players without it:
   ```json
   "Dependencies": [ { "UniqueID": "ChromaGolem.RainbowAnalytics", "IsRequired": false } ]
   ```
3. Copy [`api/IRainbowAnalyticsApi.cs`](api/IRainbowAnalyticsApi.cs) into your project (SMAPI's
   standard mod-provided API: no DLL reference) and register in `GameLaunched`:
   ```csharp
   private IRainbowAnalyticsApi rainbow;

   public override void Entry(IModHelper helper)
   {
       helper.Events.GameLoop.GameLaunched += (_, _) =>
       {
           rainbow = helper.ModRegistry.GetApi<IRainbowAnalyticsApi>("ChromaGolem.RainbowAnalytics");
           rainbow?.Register("rbm_your_mod_key");
       };
   }
   ```
4. That's all for errors. Optional: `rainbow?.Event("config:faster_kegs:on")`,
   `rainbow?.Breadcrumb("Day started")`, `rainbow?.Progression("complete", "quests", "lost_tools")`,
   `rainbow?.SetDimension(1, Context.IsMainPlayer ? "host" : "farmhand")`, `rainbow?.Error(ex)`.

[`example/ExampleRainbowMod`](example/ExampleRainbowMod) is a complete mod doing this.

Prefer a direct reference? Reference `RainbowAnalytics.Mods.dll` from the installed mod's folder
with `Private="false"`, make the dependency required, and call `RainbowMod.Register(this, "rbm_...")`
in `Entry`. The API route is the one we recommend for Stardew.

### What gets reported for your mod

- Every ERROR line SMAPI writes for your mod: "This mod failed in the GameLoop.DayStarted event"
  with the exception, and your own `Monitor.Log(..., LogLevel.Error)` lines.
- Game-loop crashes and unhandled exceptions SMAPI logs under its own name, when your code is in
  the stack (the core matches stack frames, Harmony patches owned by your mod, and text stacks).
- Errors that touch no registered mod are dropped on the player's PC.

How: one Harmony postfix on SMAPI's internal `Monitor.Log`/`LogOnce` reads each line after SMAPI
writes it, with the writing mod's id. If a SMAPI update moves that method, Rainbow logs a TRACE line
and only `Error()` calls are reported; nothing breaks.

**Development data:** runs with a debugger attached (launching from Visual Studio or Rider), with
SMAPI's `DeveloperMode` on, or with `RAINBOW_ENVIRONMENT=development` go to your mod's Development
data, out of its real reports.

## For players

- Sends nothing unless a mod you use registered with it.
- **Nexus Mods build (default):** asks first. Nothing is sent until you say yes. When a Rainbow mod
  errors, an in-game question offers *Send it*, *Always send for Rainbow mods* or *Don't send*.
- **ModDrop/CurseForge build:** a one-time notice (SMAPI console and an in-game dialogue box), crash
  reports on, one switch to turn them off.
- Switches: `config.json`, Generic Mod Config Menu, or the console: `rainbow`, `rainbow crashes off`,
  `rainbow usage off`, `rainbow ask on`.
- Sent: the error and stack trace (user names removed from paths), game and SMAPI versions, the
  loaded mods and their versions, and a random id for this install
  (`%AppData%/StardewValley/.smapi/mod-data/chromagolem.rainbowanalytics`). Never your name, Steam
  or Nexus account, farm or save files.

## Building and tests

```bash
dotnet/smapi/tests/run.sh   # .NET 8 SDK + .NET 6 runtime; downloads SMAPI 4.5.2's release
```
Builds the mod against SMAPI's own `StardewModdingAPI.dll` (no game install), packages
`Rainbow Analytics <version>.zip` (`-p:PackageMod=true`), builds the ModDrop variant
(`-p:RainbowDistribution=moddrop`) and the example mod, and runs 7 unit tests, including the log
patch applied to **real SMAPI 4.5.2** with SMAPI's Harmony on .NET 6: an ERROR line from a mod's
monitor arrives with that mod's id; INFO lines and Rainbow's own lines don't.

To build into your game: `dotnet build -c Release -p:GamePath="<Stardew folder>" -p:PackageMod=true`.

### Not verified yet (Stardew can't run in CI)

The game was never started with this mod. Before the first release, in a real game with SMAPI:

- [ ] SMAPI loads Rainbow; `rainbow` in the console prints the status.
- [ ] Generic Mod Config Menu shows the three switches and saves them.
- [ ] Example mod with a real key: the session shows up on rainbowanalytics.gg.
- [ ] Throw in a `DayStarted` handler: in ask mode the question box appears when the player is free;
      *Send it* sends; the error page has the stack and the mod list.
- [ ] ModDrop build: notice appears once (console + dialogue box), then never again.
- [ ] `Game1.drawObjectDialogue` and `createQuestionDialogue` are found by reflection (if not, a TRACE
      line says so and the console still works).

Version bumps: `dotnet/Directory.Build.props`, `RainbowAnalytics/manifest.json` (run.sh checks).
Store text: [LISTING.md](LISTING.md).
