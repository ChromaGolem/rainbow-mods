# Changelog: Rainbow Analytics for The Sims 4

Bump `__version__` in `src/rainbow_analytics/__init__.py` and `VERSION` in `src/rainbow_analytics/game.py`
(a test checks they agree), add an entry here, and merge to main: `python-release.yml` tags
`mods-python-v<version>` and attaches the CurseForge and Nexus zips to a GitHub release.

## 0.1.0 (Dec 18, 2026)
- First release. One library mod (`rainbow_analytics.ts4script`) shared by every mod that uses it.
- Errors from `sims4.log.exception` (what writes lastException.txt) and the Sims 4 Community
  Library's exception handler, sent only to the mods whose code is in the traceback, with the game
  version and installed packs. `register`, `event`, `track`, `progression`, `breadcrumb`, `error`,
  `guard`, `set_fields`.
- One-time notice on the first lot load with a Turn off button (CurseForge download); the Nexus
  download asks before sending anything. `settings.cfg` and `rainbow.*` cheat commands.
- Offline queue with backoff and the server's rate limits; recovers the session end after a crash.
- Its own TLS 1.3 client in plain Python, because the game's Python has no `ssl` module.
