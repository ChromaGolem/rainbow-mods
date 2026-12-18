# The contract every mod library follows

Every stack in this repository (C#, Java, Lua, native) behaves the same way toward players, mod
authors and the Rainbow Analytics collector. A new stack follows these rules too.

## Shape

- **One shared library mod per loader** that other mods depend on (like R2API, LethalLib or Fabric
  API), never a copy bundled into each mod: one notice, one offline queue, one install id, one
  place that decides whose error is whose.
- **Author API**, idiomatic per language, two calls minimum:
  - C#: `RainbowMod.Register(this, "rbm_...")`, then `rainbow.Event("config:hard_mode", 1)`
  - Java: `RainbowMod.register("modid", "rbm_...")`, then `RainbowMod.of("modid").event("config:hard_mode", 1)`
  - Lua: `local rb = Rainbow.register{ id = "modid", key = "rbm_..." }`, then `rb:event("config:hard_mode", 1)`
  - Python (The Sims 4): `rb = rainbow_analytics.register("modid", "rbm_...")`, then `rb.event("config:hard_mode", 1)`

  Also errors, breadcrumbs, and progression and design events as in the engine SDKs.
- **Attribution**: an error reaches a mod only if that mod's code is in the stack (assembly,
  namespace, mixin or Harmony patch owner, Lua source path, DLL or plugin in a crash log). Errors
  that touch no registered mod are dropped on the player's machine.
- **Context** on every event: host game and version, loader and version, mod version, and the list
  of loaded mods (public ids and versions; stored once per distinct list, events carry its hash).
- **Player id**: a random install id per game install, shared by every Rainbow mod there. Never
  Steam ids, user names or save data; user names are scrubbed out of file paths in stack traces.
- **Keys**: the key inside a mod (`rbm_...`) can only send. A game's secret key never ships in a mod.
- **Consent**, switchable per distribution site:
  - *notice* (Thunderstore, Steam Workshop, Modrinth, CurseForge): crash reports on, with a
    one-time in-game notice that says what is sent and a one-line off switch in the loader's normal
    config. Usage events follow the same switch and can be turned off on their own.
  - *ask* (Nexus Mods, or wherever an author prefers): nothing is sent until the player says yes.
- **Never**: self-update, download code, obfuscate, block the game thread, or crash the game.
- **Development data**: runs on a mod author's own machine (debug builds, dev switches) go to
  Development data, not the mod's live numbers.
- `sdk_version` is `rainbow-<stack> X.Y.Z`, with stacks `bepinex`, `melonloader`, `smapi`,
  `rimworld`, `tmodloader`, `bannerlord`, `ksp`, `fabric`, `neoforge`, `hytale`, `steamodded`, `gmod`, `cet`,
  `native-uploader`, `sims4` (loader `ts4script`, host_game `the-sims-4`).
- **Tests**: unit tests, an end-to-end run against the real collector, and a CI job. A library is
  never described as tested in a game it hasn't been run in.

## Wire protocol

The same GameAnalytics-style collector and JSON event batches as the engine SDKs; only the key and
a few fields differ.

- **Mod key**: `rbm_` + 32 lowercase hex characters, in the URL where a game key goes:
  `POST /v2/{mod_key}/events`, and `/init`, `/crash_reports`, `/crash_reports/{id}/complete`,
  `/attachments`, `/attachments/{id}/complete`, `/setup_check`. Signing is optional: send no
  `Authorization` header, or base64(HMAC-SHA256(raw body, mod key)). A wrong signature is a 401.
  Remote configs come back empty for mod keys.
- **Top-level fields** on every event (strings, at most 64 characters): `host_game_version`,
  `loader`, `loader_version`, `modpack_hash`. The mod's version goes in `build` (`mod_version` is
  accepted when `build` is absent). `host_game` (a slug such as `lethal-company`) and `mod_id` go in
  properties.
- **Mod list**: a top-level `"mods": [{"id": "...", "version": "..."}]` with every loaded mod,
  this one included (at most 500; id at most 128 characters, version at most 64). Sent on the
  session start event and whenever the list changes; other events carry only `modpack_hash`.
- **modpack_hash**: the first 16 hex characters of SHA-256 over the lines `{lowercase id}@{version}`,
  sorted by byte order, de-duplicated and joined with `\n` (no trailing newline). Test vector:
  `[{"id":"B","version":"2"},{"id":"a","version":"1.0"}]` gives `a@1.0\nb@2` and `a754b323def5d248`.
- **Rate limits** per install id: 1,000 events and 100 errors an hour, and 20,000 events per IP an
  hour. The reply stays 200 (never resend the batch) with `Retry-After: <seconds>` and
  `{"rate_limited": true, "retry_after": <seconds>, "dropped": <n>}`. Stop sending until then and
  keep queuing locally (bounded, oldest dropped).
- **Errors** are `category: "error"` events with the attributed stack in `message`.
- **Development runs** send `"environment": "development"`.

## Relay stacks (Baldur's Gate 3, Hogwarts Legacy; lua/, Dec 18)
- Script Extender (BG3) and UE4SS (Hogwarts Legacy) Lua can't make web requests. Their Lua packages write one request file per channel (`<channel>.request`) into a relay folder and read `<channel>.response`; Rainbow's native helper (lua/relay/rainbow_relay.c) does the POST. Format in `Core.file_relay` (lua/core/rainbow_core.lua).
- The helper only sends to the server in its own settings file, at `/v2/<rbm_ key>/events`, refuses anything else (bad key, wrong length, not a JSON array), never sends one request id twice, and passes back status, Retry-After and the reply body.
- BG3: `bin\NativeMods\RainbowAnalytics.dll` via Native Mod Loader (Andrew approved the requirement, Dec 18); relay folder `%LOCALAPPDATA%\Larian Studios\Baldur's Gate 3\Script Extender\RainbowAnalytics\relay\`. Hogwarts: `Mods\RainbowAnalytics\dlls\main.dll` (UE4SS C++ mod; `start_mod` returns no object), relay `Mods\RainbowAnalytics\relay\`.
- Consent: notice mode, but nothing leaves the machine before the player has seen the one-time notice (BG3: SE IMGUI window; Hogwarts: the helper's Windows message box). Then automatic, with an off switch.
- host_game keys: `baldurs-gate-3` (loader `bg3se`), `hogwarts-legacy` (loader `ue4ss`). sdk_version `rainbow-bg3 X.Y.Z`, `rainbow-ue4ss X.Y.Z`.
