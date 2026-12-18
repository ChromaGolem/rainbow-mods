# Rainbow Analytics for Java mods (Minecraft Fabric, NeoForge, Hytale)

**See where your mod crashes, on which game and loader versions, next to which other mods, and which of your features people actually use.**

Rainbow Analytics is a small library mod. Players install it once; every mod that uses it shares it.
It reports crashes and uncaught exceptions that involve *your* code without you catching anything,
and sends the usage events you choose. Players see a one-time notice and can turn it off.

| Loader | Game | Library mod | Status |
| --- | --- | --- | --- |
| Fabric | Minecraft 26.1+ (Java 25) | `rainbow_analytics` | Available (built in CI against 26.4) |
| NeoForge | Minecraft 26.1.2+ (Java 25) | `rainbow_analytics` | Available (built in CI against 26.1.2) |
| Hytale | Server plugins | `gg.rainbowanalytics:RainbowAnalytics` | Beta: never run on a real Hytale server yet |

Builds for Minecraft 1.21.1 and 1.20.1 are next.

## Add it to your mod (5 minutes)

1. Add your mod at [rainbowanalytics.gg](https://rainbowanalytics.gg) (it counts as one game; the Solo Dev plan is free for one) and copy its **mod key** (`rbm_...`). The mod key can only send events, so it's safe to ship in your jar. Never ship a secret key.

2. Depend on the library.

   **Fabric** (`build.gradle`, then `fabric.mod.json`):
   ```groovy
   repositories { maven { url = 'https://api.modrinth.com/maven' } }
   dependencies { implementation 'maven.modrinth:rainbow-analytics:0.1.0+fabric' }
   ```
   ```json
   "depends": { "rainbow_analytics": ">=0.1.0" }
   ```

   **NeoForge** (`build.gradle`, then `neoforge.mods.toml`):
   ```groovy
   repositories { maven { url = 'https://api.modrinth.com/maven' } }
   dependencies { implementation 'maven.modrinth:rainbow-analytics:0.1.0+neoforge' }
   ```
   ```toml
   [[dependencies.examplemod]]
   modId = "rainbow_analytics"
   type = "required"
   versionRange = "[0.1.0,)"
   ordering = "NONE"
   side = "BOTH"
   ```

   **Hytale** (`manifest.json`; compile against `rainbow-analytics-hytale-0.1.0.jar` with `compileOnly files(...)`):
   ```json
   "Dependencies": { "gg.rainbowanalytics:RainbowAnalytics": ">=0.1.0" }
   ```

3. Register once, as early as you can:
   ```java
   import gg.rainbowanalytics.mods.RainbowMod;

   public final class ExampleMod implements ModInitializer {          // NeoForge: your @Mod constructor
       @Override                                                       // Hytale: your plugin's setup()
       public void onInitialize() {
           RainbowMod.register("examplemod", "rbm_0123456789abcdef0123456789abcdef");
       }
   }
   ```
   Use your mod id exactly as the loader knows it (`fabric.mod.json`, `neoforge.mods.toml`, or Hytale's `Group:Name`).

4. Launch the game. Your session appears in **Live events** within about 20 seconds. Runs from your IDE (`runClient`, `runServer`) go to your mod's **Development data**, so they never mix with players' numbers.

That's all you need for crash reports.

## Usage events (optional)

```java
RainbowMod rb = RainbowMod.of("examplemod");

rb.event("config:hard_mode", 1);                       // design event: up to five ':' parts, optional number
rb.event("boss:warden:summoned");
rb.track("structure_found", Map.of("type", "ancient_city", "depth", -52));   // named event with fields
rb.progression(RainbowMod.Progression.COMPLETE, "chapter1", "the_nether");
rb.dimension(1, "hardcore");                           // split later events by up to three values

rb.breadcrumb("Loaded 12 custom recipes");             // kept for your next error report
rb.error(e);                                           // an exception you caught
rb.error("Couldn't read config/examplemod.json, using defaults");
```

Every call returns at once, is safe from any thread (render thread, server thread, worldgen workers), and never throws.
Before `register` (or if the player turned Rainbow off) the calls do nothing.

## What gets reported for you

- **Crashes.** When Minecraft crashes it writes `crash-reports/crash-*.txt` and exits. Rainbow reads new reports as the game closes and at the next launch, and sends the description, exception and stack to each registered mod whose code is in it. The report's system, world, player and entity details are never read.
- **Uncaught exceptions** on any thread.
- **Quiet failures**: exceptions caught and logged at ERROR without crashing (Minecraft's Log4j; on Hytale, SEVERE log records such as a failing event handler or command). Sent as errors, crashes as critical.
- Who gets an error: your mod, only if its code is in the stack: a class from a package in your jar, a Mixin handler you injected (`handler$zza000$examplemod$...`), your jar named in a stack line, or "from mod examplemod" in the crash report's Mixin section. An error that touches no registered mod is never sent anywhere.
- Each event carries the game and loader versions, your mod version (`build`), and a hash of the player's mod list; the full list (ids and versions) is sent once per session. Your dashboard uses them for the **Mod conflicts** card and the game-update alert.

## What players see and control

The first time the title screen opens after a Rainbow mod is installed, players see one screen:

> **Crash reports for your mods**
> examplemod uses Rainbow Analytics to send crash reports and usage stats to its author, so they can fix crashes faster. Sent: errors that involve that mod, which features are used, game and mod versions, your mod list and OS, and a random install id. Never your username, account, worlds or chat. Turn either off any time in config/rainbow-analytics.toml.
>
> [Got it] [Turn off]

`config/rainbow-analytics.toml` (on Hytale, in the plugin's data folder):

```toml
crash_reports = true      # send crash reports to the authors of the listed mods
usage_stats = true        # which features and settings are used; can be off on its own
consent = "notice"        # "ask": nothing is sent until the player says yes

[mods]
examplemod = false        # turn Rainbow off for one mod
```

In `ask` mode a crash report waits on disk until the player answers "Send crash reports to mod authors?".
Dedicated servers and Hytale servers print the notice in the console instead.

Privacy details:
- The player id is a random id made for this game install, shared by every Rainbow mod in it. No Minecraft or Hytale account ids, usernames, worlds, saves or chat.
- Home folders and user names are removed from file paths in stack traces, and the signed-in player name is removed from anything sent.
- Nothing is sent from mods that don't use Rainbow. The library never updates itself, downloads code, or runs on the game thread.
- Source: this folder, MIT licensed.

## How it's built

- `core/`: plain Java 17 bytecode, no dependencies. `RainbowMod` (the API), `internal/Core` (the shared runtime: one daemon sender thread, consent, a disk queue per mod of at most 500 events), `internal/Attribution`, `minecraft/CrashReports`.
- `fabric/`, `neoforge/`, `hytale/`: thin adapters that tell the core about the game (`Platform`) and draw the notice. Each compiles the core's sources into its jar, so players install one file.
- Wire format: the collector's mod-key contract (`POST /v2/{rbm_ key}/events`, signed with the mod key), `sdk_version` `rainbow-fabric|neoforge|hytale 0.1.0`. On a `Retry-After` from the per-install rate limit it stops sending until then and keeps queuing locally.

## Tests

```bash
java/gradlew -p java :core:test        # 23 unit tests, fake HMAC-checking collector
java/tests/e2e.sh                               # against the Rails collector (needs DATABASE_URL)
java/gradlew -p java/fabric build      # needs maven.fabricmc.net and Mojang's servers
java/gradlew -p java/neoforge build    # needs maven.neoforged.net
java/gradlew -p java/hytale build      # stubs; -PhytaleServerJar=/path/HytaleServer.jar for the real API
```
CI runs all of these (job `java_mods_sdk`).

### Before marking Hytale available
1. Build with `-PhytaleServerJar=` pointing at a current HytaleServer.jar.
2. Drop `rainbow-analytics-hytale-0.1.0.jar` and a test plugin that registers and throws from a command into a server's `mods/`.
3. Check: the console notice lists the test plugin; the session, the event and the command's exception (attributed to the plugin) arrive in Live events; `rainbow-analytics.toml` appears in the plugin's data folder; `/plugin reload` doesn't duplicate events.

## Version bumps

Change `VERSION` and `Core.VERSION` together (a test checks), and add a line to `CHANGELOG.md`.
