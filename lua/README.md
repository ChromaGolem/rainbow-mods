# Rainbow Analytics: Lua mod libraries

Crash and error reports for mod authors, in five Lua modding scenes:

| Game | Loader | Package | Players install | Authors call |
| --- | --- | --- | --- | --- |
| Balatro | Steamodded (+ Lovely) | `steamodded/RainbowAnalytics` | a mod folder in `Mods/` | `Rainbow.register { key = "rbm_..." }` |
| Garry's Mod | GLua addons | `gmod/rainbow_analytics` | a Workshop item (required item) | `Rainbow.Register({ id = "myaddon", key = "rbm_..." })` in `RainbowReady` |
| Cyberpunk 2077 | Cyber Engine Tweaks | `cet/RainbowAnalytics` | a Nexus download (CET mod) | `GetMod("RainbowAnalytics").register{ id = "MyMod", key = "rbm_..." }` |
| Baldur's Gate 3 | Norbyte's Script Extender | `bg3/RainbowAnalytics` (pak) + `bin/NativeMods` helper | two Nexus files (pak + NativeMods dll; needs Native Mod Loader) | `Mods.RainbowAnalytics.Rainbow.register{ id = "MyMod", key = "rbm_...", uuid = "..." }` |
| Hogwarts Legacy | UE4SS Lua mods | `ue4ss/Mods` (+ the helper as `dlls/main.dll`) | a Nexus download into UE4SS's `Mods/` | `require("RainbowAnalytics").register{ id = "MyMod", key = "rbm_..." }` |

Each package is one **library mod** that other mods depend on, never a copy bundled inside each
mod: one notice or question for the player, one offline queue, one install id, one place that
decides which mod an error belongs to. All five share `core/rainbow_core.lua` (copied into each
package by `build.sh`, so a package works on its own when a player drops its folder in). The core
runs on LuaJIT and Lua 5.1 (Balatro, Garry's Mod, CET) and Lua 5.4 (Script Extender, UE4SS).

Script Extender and UE4SS can't make web requests from Lua, so those two packages hand each batch
to Rainbow's small native helper (`relay/rainbow_relay.c`, one C file) through a request file and
read its answer from a response file (`Core.file_relay`). The helper only POSTs to the Rainbow
server in its own settings file, at `/v2/<rbm_ key>/events`, so no mod can use it to reach
anywhere else; it never downloads or runs anything. In BG3 it's a NativeMods dll (Native Mod
Loader); in Hogwarts Legacy it's a UE4SS C++ mod in the same folder as the Lua library, so players
install nothing extra.

The rules every stack follows are in the shared contract
([docs/contract.md](../docs/contract.md)): mods are games on Rainbow,
mod keys (`rbm_...`) can only send, nothing is sent unless a mod registers, errors reach a mod only
when its code is in the stack, players get a notice (or a question, on Nexus Mods) and an off
switch, and nothing personal leaves the machine.

## What gets sent

- On each game start, per registered mod: a session start with the list of loaded mods (public
  ids and versions; sent again only when the list changes, the modpack hash on everything else).
- Errors from the mod's own code: message, stack traceback, breadcrumbs (the loader's warnings and
  the mod's own notes), and a few facts about the game (Balatro: ante, deck, stake, game state;
  GMod: realm, gamemode, map, player count; CET: whether a save is loaded).
- Usage events the mod author chooses (`rb:event`, `rb:track`, `rb:progression`), only when the
  player allows usage too.
- A session end when the game quits (or, after a hard crash, on the next start).

Every event carries a random install id, the game version, the loader and its version, the mod's
version and `sdk_version` (`rainbow-steamodded`, `rainbow-gmod`, `rainbow-cet`). Messages, stack
traces and breadcrumbs are scrubbed of home folder names, Steam ids (both forms) and e-mail
addresses before they are queued. Nothing reads save files, Steam profiles or IP-based location.

## Author API (same in every package)

```lua
local rb = Rainbow.register { id = "my_mod", key = "rbm_...", version = "1.2.0" }

rb:event("config:hard_mode", 1)                     -- design event: up to 5 parts, optional number
rb:event("joker:bought", { joker = "j_blueprint" }) -- or fields instead of a number
rb:track("run_end", { ante = 8, won = true })        -- named event with typed properties
rb:progression("start", "ante1")                    -- start / complete / fail, up to 3 names, score
rb:breadcrumb("opened the shop")                    -- kept for the next error, never sent alone
rb:error("couldn't parse config", "warning")        -- an error you caught yourself
rb:set_fields({ difficulty = "hard" })              -- fields on every event and error from this mod
local safe = rb:guard(fn)                           -- errors in fn reach you, then are raised again
local ok, err = rb:pcall(fn, ...)
rb:enabled()                                        -- is anything sent right now?
```

Garry's Mod also has the GLua spellings (`Rainbow.Register`, `rb:Event`, `rb:Track`,
`rb:Guard`...). `usage = false` in `register` makes a mod crash-reports-only.

## How each community expects this to work (research notes)

**Steamodded (Balatro).** Mods are folders in `%AppData%/Balatro/Mods` with a JSON metadata file
(`id`, `name`, `author`, `prefix`, `main_file`, `dependencies`); Steamodded loads them by
`priority` and refuses to load a mod whose dependency is missing. Steamodded names every mod chunk
`=[SMODS <mod id> "<file>"]`, so a traceback says exactly which mod's file each frame is in: that
is how errors are attributed. Its crash handler (`love.errorhandler`, StackTracePlus) shows the
error, traceback and mod list with "C to copy"; Rainbow wraps it and leaves the screen as it is.
Steamodded ships `SMODS.https` (the game's https module on Windows, libcurl elsewhere) with an
async request on a thread, which Rainbow sends with. Settings live in a mod's `config.lua` and a
Config tab (`config_tab`), so that's where the switches are. Players get mods from GitHub, the
Steamodded index and Thunderstore, and some from Nexus Mods.

**Garry's Mod.** Addons are Workshop items, and libraries are "required items" that Steam asks
subscribers and server owners to add. Code runs in two realms; files in `lua/autorun/` run in
both. `GM:OnLuaError(error, realm, stack, addon title, Workshop id)` reports every Lua error with
the Workshop item it came from, which is the strongest attribution any stack here gets. `HTTP{}`
works from the first tick; servers with the CFC client HTTP whitelist only restrict clients,
and Rainbow's clients never make requests. Server owners configure addons with convars in
`server.cfg`, so the switches are convars. GLua uses PascalCase, so the API does too.

**Cyber Engine Tweaks (Cyberpunk 2077).** CET mods are folders in
`bin/x64/plugins/cyber_engine_tweaks/mods/` with an `init.lua`; one mod reaches another's API with
`GetMod("Name")` in `onInit`. CET's Lua is sandboxed: `io` only reaches the mod's own folder and
there is no networking, so sending goes through Red Http Client (a RED4ext plugin, used with a
Codeware proxy for the callback). CET catches errors in each mod's callbacks and writes them to
that mod's own log, which another mod can't read, so authors wrap what they want reported with
`rb:guard`. Settings UIs are ImGui windows in the CET overlay and, for many mods, Native Settings
UI. Cyberpunk mods live on Nexus Mods, whose rules restrict files that send data, so this package
asks before sending anything.

**Script Extender (Baldur's Gate 3).** SE mods are paks with `ScriptExtender/Config.json`
(`ModTable`) and `BootstrapServer.lua` / `BootstrapClient.lua`; each mod gets its own environment
and reaches another's as `Mods.<ModTable>`. SE strips `io`, `os` and `package` from Lua and has no
network API (checked in Norbyte/bg3se, Dec 2026), only `Ext.IO.SaveFile/LoadFile` under
`%LOCALAPPDATA%\Larian Studios\Baldur's Gate 3\Script Extender\`. Native code needs a loader:
Native Mod Loader (Nexus 944, a bink2w64.dll proxy, 46K endorsements) loads every dll in
`bin\NativeMods\`. SE names chunks `"<mod folder>/<file>.lua"` (dropping a trailing `_<uuid>`),
which is how errors are attributed. There's no global Lua error hook, so authors wrap listeners
and event handlers with `rb:guard`. Two contexts run (client everywhere, server on the host):
both report errors, only the client sends sessions, and they share the install id and the
player's choice through `settings.json`. The notice is an SE IMGUI window; the switch is
`!rainbow on|off|usage on|off|dev on|off|status` in the SE console. Players and authors use BG3 Mod
Manager or Vortex and Nexus Mods; dependencies go in `meta.lsx`.

**UE4SS (Hogwarts Legacy).** UE4SS Lua mods are folders in UE4SS's `Mods/` with
`Scripts/main.lua` (enabled by `enabled.txt` or `mods.txt`), and every mod gets its own Lua state,
so a library can't hand out one shared object: each mod `require`s its own copy from
`Mods/shared/` and the copies share files (install id, consent, relay). UE4SS keeps `io` and `os`
but has no web requests (only a console-flashing `io.popen`), and its Lua symbols aren't exported,
so C modules can't load. C++ mods (`dlls/main.dll`) can: the helper exports `start_mod` and returns
no mod object, which keeps it independent of UE4SS's C++ ABI and version (UE4SS skips every
callback for a mod it didn't get; checked in UE4SS-RE/RE-UE4SS, Dec 2026). Errors in hooks only go
to UE4SS's log, so authors `rb:guard` them. Hogwarts Legacy mods live on Nexus Mods.

## Consent

- **notice** (Steamodded, Garry's Mod): crash/error reports are on; the player (GMod: the server
  owner) is told once what is sent, and can switch them off in the loader's usual place
  (Balatro: Mods > Rainbow Analytics > Config; GMod: `rainbow_enabled 0`). Usage events follow
  the same switch and can be turned off on their own.
- **ask** (CET; any package with `mode = "ask"`, e.g. a Nexus Mods build of the Steamodded mod):
  nothing is sent until the player says yes. Crash reports from before the answer are kept on
  the machine (at most 5) and offered with the question; "no" deletes them.

- **notice, after the notice** (BG3, Hogwarts Legacy; Andrew's call, Nexus included): nothing
  leaves the machine until the player has seen the one-time notice (BG3: an SE IMGUI window with
  "OK, send error reports" / "Turn them off"; Hogwarts: a Windows message box from the helper,
  OK / Cancel). After OK it's automatic. Off switches: `!rainbow off` (BG3),
  `Mods/RainbowAnalytics/relay/consent.txt` `off` (Hogwarts).

Mod authors mark their own machine with the "I make mods" switch (Balatro Config tab, CET
window), `rainbow_dev 1` (GMod), `!rainbow dev on` (BG3) or `Development=true` in
`Mods/RainbowAnalytics/settings.ini` (Hogwarts), and their runs go to Development data. In Garry's Mod an addon
running from a local `addons/` folder (its Workshop item not mounted) counts as development too.

## Tests

```sh
lua/tests/run.sh       # unit tests: core under LuaJIT, Lua 5.1 and 5.4, each adapter against a fake of its loader, the relay helper
lua/tests/e2e.sh       # end to end: each adapter, real HTTP, the Rails collector (RAINBOW_APP_DIR) (needs a test database)
lua/relay/build.sh     # the helper's Windows dlls (MinGW) and its test build; CI loads the dlls on Windows (lua_relay_windows)
```

The adapter tests and the end-to-end test run the real package code against fakes of the
Steamodded/LÖVE/Balatro, GMod, CET/Codeware/Red Http Client, Script Extender and UE4SS APIs
(`tests/fake_*.lua`). The BG3 and UE4SS end-to-end runs go Lua -> request file -> the real helper
(its test build) -> the collector. **None of the five packages has been run inside its game yet**,
and the helper dlls have only been loaded by a test harness on Windows, never by Native Mod Loader
or UE4SS. Before each first store release, run the
checklist below in the real game.

### Manual checklist (per game, before the first release)

Balatro + Steamodded:
1. Copy `steamodded/RainbowAnalytics` to `Mods/`, and a test mod that registers with a dev key.
2. Start the game: the notice appears on the main menu once; "OK" closes it.
3. Mods > Rainbow Analytics > Config shows the three switches; turn on "I make mods".
4. Start a run, trigger an error in the test mod (e.g. a joker whose `calculate` indexes nil).
5. The crash screen looks as before; the error is on the mod's Errors page (Development data)
   with ante, deck and game state, within a minute or after the next start.
6. Repeat with an error in another mod only: nothing arrives.

Garry's Mod:
1. Put `gmod/rainbow_analytics` and a test addon in `garrysmod/addons/`; start a listen server.
2. The console prints the notice once; `rainbow_status` lists the test addon.
3. Trigger a server error and a client error in the test addon: both arrive, realm server and
   client, as Development data (the addon isn't from the Workshop).
4. `rainbow_enabled 0`: nothing more arrives. Check the client never makes HTTP requests
   (`developer 1`, no `HTTP` lines from the client realm).

Cyberpunk 2077 + CET:
1. Install CET, RED4ext, Codeware and Red Http Client; copy the `cet` package's folder into
   CET's `mods/`, and a test mod that registers in `onInit` and guards a function.
2. Open the CET overlay: Rainbow's window asks; answer "Error reports only".
3. Trigger an error in the guarded function: it arrives with the game and CET versions.
4. Without Red Http Client, the window says reports stay in the folder.

Baldur's Gate 3 + Script Extender + Native Mod Loader:
1. Install SE and Native Mod Loader; pack `bg3/RainbowAnalytics` with LSLib (or use the release
   zip) and enable it in BG3 Mod Manager; put `RainbowAnalytics.dll` + `.ini` in `bin\NativeMods\`.
2. A test mod that lists Rainbow in meta.lsx, registers with a dev key and its UUID, and guards an
   Osiris listener that indexes nil.
3. Load a save: the notice window appears once; OK. `!rainbow status` says the helper is answering.
4. Trigger the error: it arrives (Development data after `!rainbow dev on`) with the load order.
5. `!rainbow off`: nothing more arrives. Without the NativeMods dll, `!rainbow status` says the
   helper isn't answering and reports wait in `Script Extender\RainbowAnalytics\`.
6. Multiplayer: host and client both report; only clients send sessions.

Hogwarts Legacy + UE4SS:
1. Install UE4SS for Hogwarts Legacy; copy the release zip's `Mods/` into UE4SS's mods folder
   (check where: `Win64/Mods` or `Win64/ue4ss/Mods`).
2. Start the game with a test mod that `require`s RainbowAnalytics and guards a key bind that
   indexes nil. The notice box appears once before the first report (check it doesn't hide behind
   a fullscreen window; if it does, that's the first fix). OK.
3. Press the key: the error arrives with the game version from the exe.
4. UE4SS's log shows "Failed to start"-style lines for RainbowAnalytics? Expected wording and
   harmlessness to confirm: the helper returns no mod object on purpose.
5. `relay/consent.txt` `off`: nothing more arrives.

## Packaging and stores

- `build.sh` copies the core into each package. `tests/run.sh` fails if a copy is stale.
- Downloads on the site: `/downloads/mods/steamodded`, `/downloads/mods/gmod`,
  `/downloads/mods/cet` (zips laid out the way each game installs them). BG3 and Hogwarts Legacy
  include a compiled dll, so they're GitHub release files only (`lua-release.yml`: the UE4SS zip
  and the BG3 NativeMods zip are built with MinGW; the BG3 pak with LSLib's Divine on Windows).
- Store text and the steps that need the publisher's store accounts: `listings/LISTINGS.md`.
