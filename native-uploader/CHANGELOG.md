# Changelog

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
