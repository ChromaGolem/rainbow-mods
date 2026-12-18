# Rainbow Analytics for Terraria (tModLoader)

A tModLoader mod that sends the errors of the mods that use it to their authors, with the Terraria
and tModLoader versions and the enabled mod list. On its own it does nothing: a mod has to register
with its mod key. Built on the shared C# mod core (`dotnet/core`, shipped as
`lib/RainbowAnalytics.Mods.dll` through `dllReferences`); `sdk_version` is `rainbow-tmodloader <version>`.

`side = NoSync`: a client or server without it plays normally with one that has it.

## For mod authors

1. On rainbowanalytics.gg, add your mod (pick Terraria) and copy its mod key (`rbm_...`). It can
   only send, so it's safe to ship.
2. Either reference it directly (Rainbow becomes required, and the Workshop subscribes players to it):
   ```ini
   modReferences = RainbowAnalytics
   ```
   ```csharp
   public class HookshotPlus : Mod
   {
       internal static RainbowMod Rainbow;
       public override void Load() => Rainbow = RainbowMod.Register(this, "rbm_your_mod_key");
   }
   ```
   or keep it optional with tModLoader's usual `Mod.Call` pattern:
   ```ini
   weakReferences = RainbowAnalytics
   ```
   ```csharp
   public override void Load()
   {
       if (ModLoader.TryGetMod("RainbowAnalytics", out Mod rainbow))
           rainbow.Call("Register", this, "rbm_your_mod_key");
   }
   ```
3. Optional: `Rainbow.Event("boss:defeated:storm_warden")`, `Rainbow.Breadcrumb(...)`,
   `Rainbow.Progression(...)`, or the same through `Call("Event", this, ...)`. Every call is listed
   in [`ModCalls.cs`](RainbowAnalytics/ModCalls.cs).

### What gets reported for your mod

Rainbow adds a log4net appender to tModLoader's log and sees every ERROR and FATAL line: your
`Logger.Error(...)` (each mod's logger is named after it), load failures, and crashes tModLoader
logs before closing, including unhandled exceptions. Exceptions go to the core as objects, so
attribution uses the real stack: your assembly, or your logger. "Silently caught" first-chance
warnings are left alone (many are exceptions a mod caught on purpose). Errors that touch no
registered mod stay on the player's PC.

**Development data:** a debugger attached, `RAINBOW_ENVIRONMENT=development`, or any enabled mod that
also has a folder in `ModSources` (you build it locally with Develop Mods).

**Reloading mods:** `Unload()` removes the appender, ends sessions and calls the core's `Shutdown()`, so
the assembly can unload and the next load starts clean.

## For players

- One notice in chat the first time you enter a world (and in the log), crash reports on.
- Settings > Mod Configuration > Rainbow Analytics (client side): crash reports, usage counts, ask
  before sending. Or in chat: `/rainbow`, `/rainbow off`, `/rainbow usage off`, `/rainbow ask on`.
- Ask mode: on an error, chat asks whether to send it; answer `/rainbow yes`, `/rainbow always` or
  `/rainbow no`. A dedicated server in ask mode sends nothing (nobody to ask).
- Sent: the error and stack trace (user names removed from paths), Terraria and tModLoader versions,
  enabled mods and versions, a random id for this install (`<tModLoader save folder>/RainbowAnalytics`).
  Never your name, Steam id, characters, worlds or server address.

## Building and tests

```bash
dotnet/tmodloader/tests/run.sh   # builds with real tModLoader (downloaded), headless
dotnet/tmodloader/tests/e2e.sh   # + test database: a real tModLoader server against Rails
```
`run.sh` builds the core into `lib/`, then has **tModLoader itself** build Rainbow and two test mods
(`tests/e2e/RainbowE2E` through `Mod.Call`, `tests/e2e/RainbowE2EDirect` through `modReferences`).
`e2e.sh` starts a real tModLoader dedicated server with the three enabled, lets it load to the world
prompt, stops it, and checks on Rails that each test mod got its own session, events, progression,
dimension, mod list and modpack hash, its own error with the stack (one logged by the mod's logger,
one by a foreign logger and attributed by stack only), and nothing that belongs to the other mod or
to no Rainbow mod.

### Not verified yet

- [ ] The in-game client (the server is tested): Mod Configuration page, chat notice, `/rainbow`.
- [ ] Mods > Reload: no "mod failed to unload" warning, events still arrive after the reload.
- [ ] Ask mode questions in chat during play.

Version bumps: `dotnet/Directory.Build.props` and `build.txt` `version` (run.sh checks).
Workshop text: [`description_workshop.txt`](RainbowAnalytics/description_workshop.txt); see LISTING.md.
