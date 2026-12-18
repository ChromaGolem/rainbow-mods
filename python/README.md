# Rainbow Analytics for The Sims 4

Error reports for Sims 4 script mod authors. When a mod that uses Rainbow causes an exception,
the same one the game writes to `lastException.txt`, its author gets the error, the traceback, the
game version and the packs the player has installed on [rainbowanalytics.gg](https://rainbowanalytics.gg),
grouped with every other player who hit it. Authors can also count things they choose.

It is one **library mod** (`rainbow_analytics.ts4script`) that players install once, like the Sims 4
Community Library. Every mod that uses it shares one notice, one off switch, one install id and one
place that decides which mod an error belongs to. On its own it sends nothing.

The shared rules every Rainbow mod library follows are in [docs/contract.md](../docs/contract.md).

## For mod authors

1. Add your mod on rainbowanalytics.gg (choose The Sims 4) and copy its mod key (`rbm_...`). The
   key can only send reports, so it's fine inside your `.ts4script`.
2. Register once, at import:

   ```python
   import rainbow_analytics

   rainbow = rainbow_analytics.register("my_mod", "rbm_your_mod_key", name="My Mod", version="1.4.0")
   ```

3. List Rainbow Analytics as a required download on your mod's page (CurseForge: a Required
   Dependency). Players who don't have it just get no reports; to make it optional, guard the import:

   ```python
   try:
       import rainbow_analytics
       rainbow = rainbow_analytics.register("my_mod", "rbm_your_mod_key", version="1.4.0")
   except ImportError:
       rainbow = None
   ```

That's all for error reports. Exceptions the game logs reach you when your code is in the
traceback: your module raised it, called the code that did, or wrapped (injected into) a game
function on the way. Errors from other mods' code, or from the game alone, stay on the player's PC.

Optional:

```python
rainbow.event("config:autonomy_off", 1)               # a count, up to 5 ':' parts, optional number
rainbow.event("career:joined", {"career": "astronaut"})  # or with fields
rainbow.track("party_thrown", {"guests": 8})          # a named event with typed properties
rainbow.progression("complete", "aspiration", "bodybuilder", score=4)
rainbow.breadcrumb("opened the planner")              # kept for your next error, never sent alone
rainbow.error(exc)                                    # an error you caught yourself (inside except)
rainbow.set_fields({"difficulty": "hard"})            # added to every event and error from your mod

@rainbow.guard                                        # errors in this function reach you, then
def on_button_pressed(...):                           # are raised again as usual
    ...

rainbow.active                                        # is anything being sent right now?
rainbow_analytics.get("my_mod")                       # the same handle from another module
```

`register(..., usage=False)` makes a mod crash-reports-only. Every call is safe at any time: it never
raises into your code and does nothing when the player turned Rainbow off.

**Your own play sessions:** type `rainbow.dev on` in the cheat console (Ctrl+Shift+C). Your sessions
then go to the mod's Development view instead of the players' numbers. `rainbow.test my_mod` sends
a test error there. `rainbow.status` shows what Rainbow sees.

**Which mod an error belongs to.** A traceback frame belongs to your mod when its module is in your
top-level package (the one that called `register`; pass `packages=[...]` if you have several) or was
loaded from your `.ts4script`. Mods built on the Sims 4 Community Library that log through
`CommonExceptionHandler` are covered too.

## For players

Put the `RainbowAnalytics` folder from the download in `Documents/Electronic Arts/The Sims 4/Mods`
and make sure script mods are allowed (Game Options > Other).

The first time a lot loads with a mod that uses it, Rainbow shows one notice naming those mods,
with a **Turn off** button. After that, errors those mods cause are sent in the background.

- **What's sent**, only for mods that use it: the error and its traceback, the game version, your
  installed packs (EP/GP/SP codes), the names of your other script mods (to spot conflicts), your
  operating system, and a random id made for this install.
- **Never sent:** your EA account or name, your Sims, households or saves, your custom content
  (`.package` files), or anything about errors other mods cause.
- **Off switch:** `rainbow.off` in the cheat console, or `crash_reports = off` in
  `The Sims 4/mod_data/rainbow_analytics/settings.cfg`. `usage_stats = off` keeps error reports and
  drops the counts; `share_mod_list = off` sends only the mods that use Rainbow.
  `ask_before_sending = on` makes it ask before anything is sent (that's how the Nexus Mods download
  ships).
- It never downloads or runs code, never updates itself, and its source is right here.
- If you use a privacy mod that blocks network access (such as Privacy Protector), Rainbow stops
  quietly for that session instead of setting off its warning again.

## How it works

The game's Python is 3.7 and has sockets, but no `ssl` module (and no OpenSSL hashes), so
`urllib` can't open an `https://` URL inside the game. The library therefore brings its own small
TLS 1.3 client (`tls.py`, `x509.py`, `crypto.py`): ChaCha20-Poly1305 and AES-128-GCM, X25519 (and
P-256 when a server asks), certificate chains checked against Mozilla's root list (`cacert.pem`,
from certifi) and the host name. Sending happens on a background thread every 15 seconds; batches
are small, one connection is reused, and the game thread never waits on the network.

| File | What |
| --- | --- |
| `src/rainbow_analytics/__init__.py` | `register`, `get`, the one hub per game run |
| `core.py` | queue on disk, sessions, consent, attribution, events (same rules as the Lua and C# cores) |
| `game.py` | the Sims 4 side: `sims4.log.exception` and S4CL wrappers, notice/question dialogs, cheat commands, settings, mod list, game version, packs |
| `transport.py` | HTTP/1.1 POST over a plain socket or the TLS client |
| `tls.py`, `x509.py`, `crypto.py` | TLS 1.3 client, certificate checks, and the cryptography in plain Python |
| `tools/build.py` | builds `rainbow_analytics.ts4script` (3.7 bytecode) and the CurseForge and Nexus zips |

Files on the player's PC: `Documents/Electronic Arts/The Sims 4/mod_data/rainbow_analytics/`
(`settings.cfg`, `state.json` with the install id and consent, `queue.txt`, `rainbow.log`).

## Build and test

The game loads only `.pyc` files compiled by Python 3.7 from a `.ts4script`, so building needs a
Python 3.7 (`py -3.7` on Windows; conda-forge or `actions/setup-python` elsewhere).

```sh
PYTHON37=/path/to/python3.7 python/tests/run.sh                 # unit tests on 3.7 and newer
python3 python/tools/build.py --python /path/to/python3.7      # -> python/dist/
RAINBOW_APP_DIR=../rainbow-analytics PYTHON37=... python/tests/e2e.sh   # against the collector
```

- `test_crypto.py`: RFC 7748, 8439, 4231, 5869 and NIST GCM vectors; ECDSA and RSA checks.
- `test_tls.py`: the TLS client against `openssl s_server` with made-up chains: both cipher
  suites, x25519 and a HelloRetryRequest to P-256, ECDSA P-256/P-384 and RSA leaves, and the
  failures that must stop it (wrong host, unknown root, expired, an intermediate that isn't a CA).
- `test_core.py`: the wire contract's modpack hash vector, scrubbing, consent rules, the queue on
  disk, retries, rate limits, attribution.
- `test_game.py`: two mods packed as `.ts4script` files and imported through zipimport against
  stand-ins for the game's modules (`fake_game.py`), sending over real HTTP.
- `test_built.py`: the built archive holds only 3.7 bytecode, and its TLS client works from inside
  it in a Python with `ssl` and `hashlib` blocked like the game's.
- `e2e.sh`: one game session with the built archive through the real collector.

The TLS client was also checked by hand against two public HTTPS servers (TLS re-terminated by
an egress proxy) from Python 3.7 with only the pure-Python hashes.

## Not verified in the real game yet

Nothing here has run inside The Sims 4. Before the first public release, on Windows and Mac:

- [ ] The library loads from `Mods/RainbowAnalytics/` with a test mod that registers
      (`rainbow.status` lists it).
- [ ] The notice appears on the first lot load, Got it / Turn off behave, `settings.cfg` follows.
- [ ] A real exception in the test mod (the kind that writes `lastException.txt`) arrives on
      rainbowanalytics.gg with the traceback, game version and packs, and an exception from the
      game alone does not.
- [ ] HTTPS to rainbowanalytics.gg completes from the game's Python (it has no `ssl`; check
      `rainbow.log` for the handshake), and the game doesn't hitch while it sends.
- [ ] The `sims4.log.exception` / `Logger.exception` and `Zone.on_loading_screen_animation_finished`
      names still match the current game patch, and the S4CL hook catches an S4CL mod's error.
- [ ] Better Exceptions and MC Command Center still produce their own reports with Rainbow installed.
- [ ] With Privacy Protector installed, Rainbow stops after one refusal and shows no repeated popups.
