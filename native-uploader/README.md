# Rainbow Analytics for Bethesda game and Cyberpunk 2077 mods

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
| Skyrim LE (2011, 32-bit) | `Data/SKSE/Plugins/RainbowAnalytics.dll` (x86 build, same layout) | [Crash Log](https://www.nexusmods.com/skyrim/mods/106929) (kGnome): `crash_*.log` next to `TESV.exe` | the mod's SKSE DLL crashed, was in the stack trace, or a parameter pointed into it |
| Starfield | `Data/SFSE/Plugins/RainbowAnalytics.dll` (same layout) | [Trainwreck](https://www.nexusmods.com/starfield/mods/5068): `My Games\Starfield\SFSE\Crashlogs\*.log` | the mod's SFSE DLL crashed, was in the call stack or on the stack |
| Fallout: New Vegas (32-bit) | `Data/NVSE/Plugins/RainbowAnalytics.dll` (x86) | [Yvile's Crash Logger](https://www.nexusmods.com/newvegas/mods/82540): `CrashLogger.log` next to `FalloutNV.exe` (+ `Crash Logs\`) | the mod's NVSE DLL in the calltrace, a register or stack value inside it, or the mod's records named in the registers/stack |
| Fallout 3 (32-bit) | `Data/FOSE/Plugins/RainbowAnalytics.dll` (x86) | [FO3 Crash Logger](https://www.nexusmods.com/fallout3/mods/27644): `CrashLogger.log`, `Crash Logs\` or `Data\FOSE\Plugins\Crash Logs\` | same as New Vegas |
| Oblivion (32-bit, xOBSE) | `Data/OBSE/Plugins/RainbowAnalytics.dll` (x86) | [Crash Logger Improved](https://www.nexusmods.com/oblivion/mods/54527): `CrashLogger.log` next to `Oblivion.exe` (+ `Crash Logs\`) | same as New Vegas |
| Oblivion Remastered | `OblivionRemastered/Binaries/Win64/OBSE/Plugins/RainbowAnalytics.dll` (OBSE64) | nothing extra: Unreal Engine's crash folders (`Saved\Crashes\*\UEMinidump.dmp`, under `My Games\Oblivion Remastered` or `%LOCALAPPDATA%\OblivionRemastered`) | the mod's OBSE64 DLL crashed, or was on the crashing thread's stack |
| Cyberpunk 2077 2.x | `red4ext/plugins/RainbowAnalytics/` | nothing extra: the game's own crash reporter writes a dump to `%LOCALAPPDATA%\REDEngine\ReportQueue` | the mod's RED4ext DLL crashed, or was on the crashing thread's stack |

How it runs: the plugin DLL does one thing at game start, it starts `RainbowCrashReporter.exe`
(shipped inside the mod) as a separate, windowless, low-priority process and passes it the game's
process id. Nothing runs inside the game: no hooks, no game addresses or structures, so it works on
every game version and can't slow down or crash the game or get in Crash Logger's way. The reporter
sends anything queued from last time, waits for the game to close, then reads the crash files that
session left. A normal quit is checked once and it exits; after a crash it looks for up to 30 seconds
(Cyberpunk's crash reporter writes a few seconds after the game is gone).

The x86 plugins (Skyrim LE, New Vegas, Fallout 3, Oblivion) start the same 64-bit reporter; it runs
outside the game, so it takes nothing from the game's 4 GB address space. Crash Logger rewrites
`CrashLogger.log` at every launch: the reporter reads it after the game closes, tells a new crash by
the file's time, ignores sessions that didn't crash, and recognizes the copies kept in `Crash Logs\`
by content so a crash is sent once. Tale of Two Wastelands runs inside New Vegas, so its crashes are
New Vegas crashes (`falloutnv`).

Not supported, and why: .NET Script Framework logs (Skyrim SE, old format); Oblivion Remastered pak
and UE4SS mods (not in a native crash in a way that can be matched); Papyrus-only and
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
2. Ship one file with your mod, `Rainbow\<your-mod-id>.json`, inside `Data\` for the Bethesda
   games (Oblivion Remastered: `OblivionRemastered\Content\Dev\ObvData\Data\`), or in the game
   folder for Cyberpunk (`<game>\Rainbow\`). See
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
   | `games` | optional: `skyrimse` (SE and AE), `skyrimvr`, `skyrimle`, `fallout4`, `fallout4vr`, `starfield`, `falloutnv`, `fallout3`, `oblivion`, `oblivionremastered`, `cyberpunk2077` |
   | `dlls` | your SKSE / F4SE / SFSE / NVSE / FOSE / OBSE / OBSE64 / RED4ext DLLs (wildcards allowed) |
   | `plugins` | your `.esp/.esm/.esl` files |
   | `scripts` | Papyrus script name patterns: their errors become breadcrumbs |
   | `paths` | Cyberpunk: your folders under the game folder (`r6/scripts/MyMod/`, `bin/x64/plugins/cyber_engine_tweaks/mods/MyMod/`): their redscript / CET / RED4ext log lines become breadcrumbs |

3. Add **Rainbow Analytics** as a Requirement on your Nexus page (and in your FOMOD or Collection).
4. Check it on your own PC. The reporter is in the installed mod
   (`Data\<SE>\Plugins\RainbowAnalytics\RainbowCrashReporter.exe`, `OblivionRemastered\Binaries\Win64\OBSE\Plugins\RainbowAnalytics\`,
   or `red4ext\plugins\RainbowAnalytics\`):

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

- `internal/crash`: one parser per crash logger family (`formats.go`): Crash Logger / Buffout 4 /
  Trainwreck logs (`crashlog.go`: exception, call stack incl. Crash Logger 1.20's merged
  `[P]`/`[S]` stack, stack, `File:` and `Modified by:` plugin references, script extender plugin
  list, load order); Cobb's Crash Logger and its forks for New Vegas, Fallout 3 and Oblivion
  (`cobb.go`: calltrace with its rebased offsets, register/stack values resolved against the module
  bases, records named in them, NVSE/FOSE/OBSE plugins, load order); kGnome's Crash Log for Skyrim LE
  (`skyrimle.go`); a minidump reader (exception, module list with file versions, return addresses on
  the crashing thread's stack) used for REDengine ReportQueue folders and Unreal Engine crash folders
  (`unreal.go`, Oblivion Remastered); and the Papyrus / redscript / CET / RED4ext logs.
- `internal/mods`: registration files and attribution. Evidence, strongest first: `crashed_in`,
  `call_stack`, `on_stack`, `records`. A mod that was merely loaded is never reported to.
- `internal/report`: builds one error event per involved mod in the shared mod contract's shape
  (`host_game`, `host_game_version`, `loader`, `loader_version`, `modpack_hash`, `mods`, mod
  version in `build`, a `crash` object so it counts as a crash) and posts it to
  `POST /v2/<mod key>/events`, gzipped and signed with the mod key. The per-install rate limit
  reply (`rate_limited`) pauses that key; network errors keep reports queued (bounded) for the next run.
- `plugin/rainbow_plugin.c`: one plugin source, plain C against each loader's documented ABI: SKSE
  `SKSEPlugin_Version` + `Query`/`Load` (x64 for SE/AE/VR, x86 for LE), F4SE and OBSE64 version data
  + `Load` (F4SE also `Query`), SFSE `SFSEPlugin_Version` + `Load`, NVSE / FOSE / xOBSE `Query`/`Load`
  (x86), RED4ext `Query`/`Supports`/`Main` as a runtime-independent loader-only plugin. Every build
  declares no addresses and no game structures. `plugin/test/harness.c` (built x64 and x86) loads each
  DLL the way its loader does and checks the reporter starts.
- `internal/app`: finding games (registry, Steam libraries, Documents including OneDrive, MO2
  instances and their mods folders), consent, the queue and the sent log.

Event ids are derived from the crash file and install id, so a report sent twice is the same event.

## Build and test

```
cd native-uploader
go test ./...
./package.sh               # the nine mod zips in dist/ (needs MinGW-w64: apt install gcc-mingw-w64-x86-64 gcc-mingw-w64-i686)
plugin/test/run.sh out/    # builds every plugin and the x64/x86 harnesses; run them on Windows (CI does)
tests/e2e.sh               # against the Rails collector (RAINBOW_APP_DIR) (needs a test database)
```

Tested here: unit tests (parsers, minidump reader, attribution, events, sender, discovery, the
one-time notice and INI switches, the whole scan → send → queue flow), the plugins' exports and
struct layouts (static asserts, checked with objdump), the end-to-end script sending real crashes for
all three games through the Rails collector, including the game-session path the plugin uses, and
the parser against real player crash logs from Crash Logger SSE 1.11 to 1.14 and Buffout 4 1.23 to
1.28. CI loads each plugin DLL on Windows the way its loader does.

Starfield, Skyrim LE, New Vegas, Fallout 3, Oblivion and Oblivion Remastered (0.2.0): the sample logs
in `testdata/` were laid out from each crash logger's source code (Trainwreck's shared format,
Yvile's Crash Logger 5.17, kGnome's Crash Log) and Unreal's crash folder layout, **not** from real
players' logs; FO3 Crash Logger and Crash Logger Improved are forks whose output may differ, and
which `Saved\Crashes` folder Oblivion Remastered uses is checked both ways. The end-to-end script sends
a New Vegas crash through the game-session path and a Starfield crash through the collector. Before
listing those games, run the checklist below on each and check the parser against a few real logs
from players. **Not yet run inside the real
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
- [ ] Starfield with SFSE + Trainwreck: sfse.log lists RainbowAnalytics; a forced crash's Trainwreck log is read.
- [ ] Skyrim LE with SKSE 1.7.3 + Crash Log: the x86 plugin loads; a crash_*.log is read.
- [ ] New Vegas with xNVSE + Yvile's Crash Logger (and once under TTW): the x86 plugin loads; a crash is
      sent once even after the next launch copies the log into `Crash Logs`.
- [ ] Fallout 3 with FOSE + FO3 Crash Logger: the x86 plugin loads; compare a real log with `cobb.go`.
- [ ] Oblivion with xOBSE + Crash Logger Improved: same.
- [ ] Oblivion Remastered with OBSE64: obse64.log lists the plugin; find where a crash's `UEMinidump.dmp` lands.
- [ ] Documents redirected to OneDrive is found.
- [ ] `SendCrashReports=false` sends nothing; `sent.log` lists everything sent.
