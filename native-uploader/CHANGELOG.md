# Changelog

## 0.2.0

- New games, each a normal requirement mod like the others: Starfield (SFSE plugin, reads Trainwreck
  logs), Skyrim LE (x86 SKSE plugin, reads Crash Log), Fallout: New Vegas (x86 NVSE plugin), Fallout 3
  (x86 FOSE plugin) and Oblivion (x86 xOBSE plugin), all three reading Cobb's Crash Logger forks
  (Yvile's Crash Logger, FO3 Crash Logger, Crash Logger Improved), and Oblivion Remastered (OBSE64
  plugin, reads Unreal Engine crash dumps). Nine zips per release.
- Crash Logger 1.20's merged "CALL STACK ([P]robable / [S]tack scan)" section is read.
- CrashLogger.log, rewritten every launch, is read once per crash; clean sessions and the copies in
  `Crash Logs` aren't sent.
- The game-session path finds the game folder when the exe is below it (Cyberpunk's `bin\x64`,
  Oblivion Remastered's `Binaries\Win64`).

## 0.1.0

First release.

- A dependency mod per game: an SKSE plugin (Skyrim SE, AE, VR), an F4SE plugin (Fallout 4 OG, NG, VR)
  and a RED4ext plugin (Cyberpunk 2077). The plugin only starts RainbowCrashReporter.exe beside it when
  the game starts; nothing runs inside the game. The reporter waits for the game to close and reads the
  crash files that session left.
- Reports send automatically after a one-time notice (Cancel turns them off); `RainbowAnalytics.ini`
  has `SendCrashReports` and `AskBeforeSending`.

- Reads Crash Logger SSE/AE/VR logs (Skyrim SE, AE, VR), Buffout 4 / Buffout 4 NG logs (Fallout 4,
  Fallout 4 VR) and Cyberpunk 2077's REDengine crash dumps.
- Mods opt in with a `Rainbow\<id>.json` registration file; a crash is reported only to mods whose DLL
  crashed, was in the call stack or on the stack, or whose plugin records were in use.
- Saves each report for the player to read, logs everything sent, queues reports while offline.
- Finds games through the registry, Steam libraries, Documents (OneDrive too) and Mod Organizer 2
  instances.
- Papyrus, redscript, CET and RED4ext log lines that name the mod's scripts or files become breadcrumbs.
- For authors: `check` (validate registrations, preview a crash's report) and `test` (a test crash to
  Development data); `settings development on` sends a PC's reports to Development data.
