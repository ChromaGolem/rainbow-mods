# Changelog: Rainbow Analytics Lua mod libraries

One version for the shared core and the three loader packages (Steamodded, Garry's Mod, Cyber
Engine Tweaks). Bump `_VERSION` in core/rainbow_core.lua, `VERSION` in each package's main file,
`version` in steamodded/RainbowAnalytics/RainbowAnalytics.json, the Thunderstore manifest, and
`RainbowAnalyticsSdk::MODS_LUA_VERSION`, then run build.sh. A test checks they agree.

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
