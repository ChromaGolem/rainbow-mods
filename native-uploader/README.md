# Rainbow Analytics for Skyrim, Fallout 4 and Cyberpunk 2077 mods

**Know when your mod is part of a crash, on players' machines you'll never see.**

Rainbow Analytics is a dependency mod, like Address Library or a RED4ext framework. Mod authors list
it as a **Requirement** on their Nexus page; players' mod managers (Vortex, Mod Organizer 2, Nexus
Collections) install it with the mod. From then on, when the game crashes and a mod that uses Rainbow
was part of the crash, that mod's author gets a short report on their mod's Errors page in Rainbow,
grouped, with game version, script extender version and the mod list it happened with.

| Game | What it installs | Crash source | How a crash is tied to a mod |
| --- | --- | --- | --- |
| Skyrim SE / AE / VR | `Data/SKSE/Plugins/RainbowAnalytics.dll` (+ `.ini`, `RainbowAnalytics/`) | [Crash Logger SSE AE VR](https://www.nexusmods.com/skyrimspecialedition/mods/59818) (most load orders already have it) | the mod's SKSE DLL crashed, was in the call stack or on the stack; or the mod's `.esp/.esm/.esl` records were in use |
| Fallout 4 OG / NG / AE, Fallout 4 VR | `Data/F4SE/Plugins/RainbowAnalytics.dll` (same layout) | [Buffout 4](https://www.nexusmods.com/fallout4/mods/47359) or Buffout 4 NG | same, with F4SE DLLs and plugins |
| Cyberpunk 2077 2.x | `red4ext/plugins/RainbowAnalytics/` | nothing extra: the game's own crash reporter writes a dump to `%LOCALAPPDATA%\REDEngine\ReportQueue` | the mod's RED4ext DLL crashed, or was on the crashing thread's stack |

How it runs: the plugin DLL does one thing at game start, it starts `RainbowCrashReporter.exe`
(shipped inside the mod) as a separate, windowless, low-priority process and passes it the game's
process id. Nothing runs inside the game: no hooks, no game addresses or structures, so it works on
every game version and can't slow down or crash the game or get in Crash Logger's way. The reporter
sends anything queued from last time, waits for the game to close, then reads the crash files that
session left. A normal quit is checked once and it exits; after a crash it looks for up to 30 seconds
(Cyberpunk's crash reporter writes a few seconds after the game is gone).

Not supported, and why: Skyrim LE / .NET Script Framework logs (old format); Papyrus-only and
CET-only (Lua) mods can't be blamed for a native crash because their code isn't in the native stack.
Their Papyrus, redscript and CET log lines do show up as breadcrumbs on crashes where the mod's DLL
or plugin was involved. CET mods' own Lua errors are covered by the Lua library (`lua`).

## For players

Nothing to do: it comes with mods that use it. The first time a report is about to be sent you see
one notice saying what is sent, with OK and Cancel (Cancel turns reports off). After that, reports go
out without asking. One line in `RainbowAnalytics.ini` (next to the DLL) changes that:

```ini
[Rainbow]
SendCrashReports=true     ; false: never send
AskBeforeSending=false    ; true: a Yes/No box after each crash instead
```

Nothing is ever sent unless a mod that uses Rainbow was part of the crash. A report contains: the
exception and where it happened (module + offset, call stack), game / script extender / mod
versions, the list of loaded mods and plugins, Windows version, graphics card name, and a random id
for that game install. Never names, Steam or GOG accounts, saves, files, or the crash log itself.
User names in paths are removed. Every report is saved in
`%LOCALAPPDATA%\RainbowCrashReporter\reports\` and everything sent is listed in
`%LOCALAPPDATA%\RainbowCrashReporter\sent.log`. It never updates itself or downloads code. The
source is open (MIT).

## For mod authors

Time to first crash: about five minutes.

1. In Rainbow, add your mod (**Add a game → Add a mod instead**, pick Skyrim, Fallout 4 or Cyberpunk 2077)
   and copy its **mod key** (`rbm_...`). The mod key can only send reports, so it's safe to ship.
2. Ship one file with your mod, `Rainbow\<your-mod-id>.json`, inside `Data\` for Skyrim and
   Fallout 4, or in the game folder for Cyberpunk (`<game>\Rainbow\`). See
   [`examples/Rainbow/my-mod.json`](examples/Rainbow/my-mod.json):

   ```json
   {
     "rainbow": 1,
     "id": "frostfall-tweaks",
     "name": "Frostfall Tweaks",
     "version": "2.1.0",
     "key": "rbm_0123456789abcdef0123456789abcdef",
     "games": ["skyrimse", "skyrimvr"],
     "dlls": ["FrostfallTweaks.dll"],
     "plugins": ["Frostfall Tweaks.esp"],
     "scripts": ["FFT_*"],
     "paths": []
   }
   ```

   | Field | |
   | --- | --- |
   | `id` | your mod's public id (Nexus page name or slug); shows in other mods' conflict cards |
   | `version` | bump it with each release: crashes are split by it |
   | `games` | optional: `skyrimse` (SE and AE), `skyrimvr`, `fallout4`, `fallout4vr`, `cyberpunk2077` |
   | `dlls` | your SKSE / F4SE / RED4ext DLLs (wildcards allowed) |
   | `plugins` | your `.esp/.esm/.esl` files |
   | `scripts` | Papyrus script name patterns: their errors become breadcrumbs |
   | `paths` | Cyberpunk: your folders under the game folder (`r6/scripts/MyMod/`, `bin/x64/plugins/cyber_engine_tweaks/mods/MyMod/`): their redscript / CET / RED4ext log lines become breadcrumbs |

3. Add **Rainbow Analytics** as a Requirement on your Nexus page (and in your FOMOD or Collection).
4. Check it on your own PC. The reporter is in the installed mod
   (`Data\SKSE\Plugins\RainbowAnalytics\RainbowCrashReporter.exe`, or `red4ext\plugins\RainbowAnalytics\`):

   ```
   RainbowCrashReporter.exe settings development on    (your PC's reports go to Development data)
   RainbowCrashReporter.exe check "C:\Users\you\Documents\My Games\Skyrim Special Edition\SKSE\crash-2026-12-18-20-15-03.log"
   RainbowCrashReporter.exe test frostfall-tweaks
   ```

   `check` validates every registration file it finds (including Mod Organizer 2's mods folder) and
   prints exactly what that crash would send, sending nothing. `test` sends one made-up crash to your
   mod's Development data so you can see it arrive.

### Nexus Mods

Nexus doesn't allow files that send data unless they're crucial or staff-approved, so Rainbow
Analytics is uploaded only after staff approve it (request text in `LISTING.md`). It's open source,
sends nothing unless a registered mod was part of a crash, shows a notice before the first report and
turns off with one INI line. Your mod itself only ships a JSON file that does nothing on its own.

## How it works

- `internal/crash`: parsers for Crash Logger / Buffout 4 logs (exception, call stack, stack,
  `File:` and `Modified by:` plugin references, SKSE/F4SE plugin list, load order), a minidump
  reader (exception, module list with file versions, return addresses on the crashing thread's
  stack), REDengine ReportQueue folders, and the Papyrus / redscript / CET / RED4ext logs.
- `internal/mods`: registration files and attribution. Evidence, strongest first: `crashed_in`,
  `call_stack`, `on_stack`, `records`. A mod that was merely loaded is never reported to.
- `internal/report`: builds one error event per involved mod in the shared mod contract's shape
  (`host_game`, `host_game_version`, `loader`, `loader_version`, `modpack_hash`, `mods`, mod
  version in `build`, a `crash` object so it counts as a crash) and posts it to
  `POST /v2/<mod key>/events`, gzipped and signed with the mod key. The per-install rate limit
  reply (`rate_limited`) pauses that key; network errors keep reports queued (bounded) for the next run.
- `plugin/rainbow_plugin.c`: the SKSE / F4SE / RED4ext plugin, plain C against each loader's
  documented ABI (SKSE `SKSEPlugin_Version` + `Query`/`Load`, F4SE `F4SEPlugin_Version` +
  `Query`/`Load`, RED4ext `Query`/`Supports`/`Main` as a runtime-independent loader-only plugin).
  `plugin/test/harness.c` loads each DLL the way its loader does and checks the reporter starts.
- `internal/app`: finding games (registry, Steam libraries, Documents including OneDrive, MO2
  instances and their mods folders), consent, the queue and the sent log.

Event ids are derived from the crash file and install id, so a report sent twice is the same event.

## Build and test

```
cd native-uploader
go test ./...
./package.sh               # the three mod zips in dist/ (needs MinGW-w64: apt install gcc-mingw-w64-x86-64)
plugin/test/run.sh out/    # builds the plugin harness; run out/harness.exe on Windows (CI does)
tests/e2e.sh               # against the Rails collector (RAINBOW_APP_DIR) (needs a test database)
```

Tested here: unit tests (parsers, minidump reader, attribution, events, sender, discovery, the
one-time notice and INI switches, the whole scan → send → queue flow), the plugins' exports and
struct layouts (static asserts, checked with objdump), the end-to-end script sending real crashes for
all three games through the Rails collector, including the game-session path the plugin uses, and
the parser against real player crash logs from Crash Logger SSE 1.11 to 1.14 and Buffout 4 1.23 to
1.28. CI loads each plugin DLL on Windows the way its loader does. **Not yet run inside the real
games**: SKSE / F4SE / RED4ext actually loading the DLL, MO2's virtual file system, and the notice
box need the manual pass below before the first release.

### Manual checklist before a release

- [ ] Skyrim SE 1.5.97 and AE 1.6.x with SKSE + Crash Logger, installed through MO2: the SKSE log
      lists RainbowAnalytics as loaded; Task Manager shows RainbowCrashReporter.exe while the game runs
      and it exits after a normal quit; a forced crash shows the one-time notice on the desktop and the
      crash arrives in Rainbow.
- [ ] Skyrim VR loads the plugin.
- [ ] Fallout 4 OG (1.10.163) and NG with F4SE + Buffout 4, installed through Vortex: same checks.
- [ ] Cyberpunk 2077 with RED4ext: red4ext.log lists the plugin; a crash's ReportQueue folder is read.
- [ ] Documents redirected to OneDrive is found.
- [ ] `SendCrashReports=false` sends nothing; `sent.log` lists everything sent.
