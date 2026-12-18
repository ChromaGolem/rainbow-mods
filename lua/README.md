# Rainbow Analytics: Lua mod libraries

Crash and error reports for mod authors, in three Lua modding scenes:

| Game | Loader | Package | Players install | Authors call |
| --- | --- | --- | --- | --- |
| Balatro | Steamodded (+ Lovely) | `steamodded/RainbowAnalytics` | a mod folder in `Mods/` | `Rainbow.register { key = "rbm_..." }` |
| Garry's Mod | GLua addons | `gmod/rainbow_analytics` | a Workshop item (required item) | `Rainbow.Register({ id = "myaddon", key = "rbm_..." })` in `RainbowReady` |
| Cyberpunk 2077 | Cyber Engine Tweaks | `cet/RainbowAnalytics` | a Nexus download (CET mod) | `GetMod("RainbowAnalytics").register{ id = "MyMod", key = "rbm_..." }` |

Each package is one **library mod** that other mods depend on, never a copy bundled inside each
mod: one notice or question for the player, one offline queue, one install id, one place that
decides which mod an error belongs to. All three share `core/rainbow_core.lua` (copied into each
package by `build.sh`, so a package works on its own when a player drops its folder in).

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

## Consent

- **notice** (Steamodded, Garry's Mod): crash/error reports are on; the player (GMod: the server
  owner) is told once what is sent, and can switch them off in the loader's usual place
  (Balatro: Mods > Rainbow Analytics > Config; GMod: `rainbow_enabled 0`). Usage events follow
  the same switch and can be turned off on their own.
- **ask** (CET; any package with `mode = "ask"`, e.g. a Nexus Mods build of the Steamodded mod):
  nothing is sent until the player says yes. Crash reports from before the answer are kept on
  the machine (at most 5) and offered with the question; "no" deletes them.

Mod authors mark their own machine with the "I make mods" switch (Balatro Config tab, CET
window) or `rainbow_dev 1` (GMod), and their runs go to Development data. In Garry's Mod an addon
running from a local `addons/` folder (its Workshop item not mounted) counts as development too.

## Tests

```sh
lua/tests/run.sh      # unit tests: core under LuaJIT and Lua 5.1, each adapter against a fake of its loader
lua/tests/e2e.sh      # end to end: each adapter, real HTTP, the Rails collector (RAINBOW_APP_DIR) (needs a test database)
```

The adapter tests and the end-to-end test run the real package code against fakes of the
Steamodded/LÖVE/Balatro, GMod and CET/Codeware/Red Http Client APIs (`tests/fake_*.lua`). **None
of the three packages has been run inside its game yet.** Before each first store release, run the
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

## Packaging and stores

- `build.sh` copies the core into each package. `tests/run.sh` fails if a copy is stale.
- Downloads on the site: `/downloads/mods/steamodded`, `/downloads/mods/gmod`,
  `/downloads/mods/cet` (zips laid out the way each game installs them).
- Store text and the steps that need the publisher's store accounts: `listings/LISTINGS.md`.
