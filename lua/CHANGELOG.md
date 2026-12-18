# Changelog: Rainbow Analytics Lua mod libraries

One version for the shared core, the loader packages (Steamodded, Garry's Mod, Cyber Engine
Tweaks, Script Extender for Baldur's Gate 3, UE4SS for Hogwarts Legacy) and the native relay
helper. Bump `_VERSION` in core/rainbow_core.lua, `VERSION` in each package's main file,
`version` in steamodded/RainbowAnalytics/RainbowAnalytics.json, the Thunderstore manifest, the
Version64 in bg3's meta.lsx and `RAINBOW_RELAY_VERSION` in relay/rainbow_relay.c, then run
build.sh. tests/run.sh checks they agree.

## 0.2.0 (Dec 18, 2026)
- Baldur's Gate 3 (Norbyte's Script Extender): a library mod (`Mods.RainbowAnalytics.Rainbow`)
  with `rb:guard` for listeners and event handlers, attribution by the `"<folder>/` chunk names
  Script Extender gives each mod's files, version and folder read from the mod's meta.lsx UUID,
  the load order as the mod list, both contexts (only the client sends sessions), a one-time
  notice window (Script Extender IMGUI) and `!rainbow on|off|usage|dev|status`. Script Extender's
  Lua can't make web requests, so batches go out through Rainbow's native helper in
  bin\NativeMods (Native Mod Loader).
- Hogwarts Legacy (UE4SS Lua mods): `require("RainbowAnalytics")` from Mods\shared, one copy per
  mod's Lua state sharing an install id and the player's choice, `rb:guard` for hooks and key
  binds, the UE4SS and pak mods as the mod list. Sends through Rainbow's UE4SS C++ mod (the same
  helper), which shows the one-time notice (a Windows message box) before the first report.
- relay/: the native helper, one C file. Sends only to the Rainbow server in its own settings, at
  /v2/<rbm_ key>/events; never downloads or runs anything.
- Core: runs on Lua 5.4 (Script Extender, UE4SS) as well as LuaJIT and 5.1; SHA-256 from integer
  operators where there's no bit library; no `os` needed; `Core.file_relay`; `sessions = false`
  for hubs that only report errors; `Hub:retry_now()`.

## 0.1.0 (Dec 18, 2026)
- First release. Shared core: one install id and one consent state per game install, offline
  queue with backoff and the server's rate limits, error attribution by stack (an error goes only
  to the mods whose code is in it), the loaded-mod list and modpack hash, scrubbing of user names,
  Steam ids and e-mail addresses.
- Steamodded (Balatro): crash reports from Steamodded's crash handler with the run's ante, deck,
  stake and game state; one-time notice on the main menu; switches in the mod's Config tab.
- Garry's Mod: OnLuaError in both realms; only the server sends, client errors are forwarded over
  net; `rainbow_enabled`, `rainbow_usage`, `rainbow_dev` convars; `RainbowReady` hook.
- Cyber Engine Tweaks (Cyberpunk 2077): asks before sending anything; `rb:guard` for the
  functions whose errors should reach the author; sends through Red Http Client; window in the
  CET overlay and a tab in Native Settings UI when installed.
