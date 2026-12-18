"""Rainbow Analytics for The Sims 4: crash reports and usage stats for script mods, sent to the
mod's own author on https://rainbowanalytics.gg.

Players install this library once (rainbow_analytics.ts4script); every mod that uses it shares one
notice, one off switch, one install id, and one place that decides which mod an error belongs to.
Nothing is sent unless an installed mod registers. Mod authors:

    import rainbow_analytics

    rainbow = rainbow_analytics.register("my_mod", "rbm_your_mod_key", version="1.2.0")
    rainbow.event("config:autonomy_off", 1)      # optional: counts you want
    rainbow.breadcrumb("opened the planner")      # optional: context for the next error

Errors the game logs (lastException) from your mod's code reach you automatically.

Source and docs: https://github.com/ChromaGolem/rainbow-mods/tree/main/python
MIT License, Copyright (c) 2026 Chroma Golem Inc.
"""

import os
import sys
import threading

from . import core

__version__ = "0.1.0"
__all__ = ["register", "get", "available", "RainbowMod", "__version__"]

RainbowMod = core.RainbowMod

_lock = threading.Lock()
_hub = []


def hub(host=None):
    """The one Hub for this game install (made, started and hooked into the game on first use).
    Tests pass their own host."""
    with _lock:
        if not _hub:
            from . import game
            h = core.Hub(host or game.Sims4Host())
            _hub.append(h)
        return _hub[0]


def _caller_location(depth):
    frame = sys._getframe(depth + 1)
    g = frame.f_globals
    module = g.get("__name__") or ""
    archive = getattr(g.get("__loader__"), "archive", None)  # the caller's .ts4script
    return module.split(".", 1)[0], archive


def register(mod_id, key, name=None, version=None, usage=True, development=None, packages=None):
    """Registers your mod and returns its RainbowMod handle (the same one if called again).

    mod_id: your mod's id, like "my_mod" (shown in Rainbow and in the player's notice as name)
    key: the rbm_ mod key from your mod's Keys & setup page (it can only send reports)
    name, version: shown to players and in Rainbow; version is the build your reports group by
    usage: False to send crash reports only, never usage events
    packages: your top-level Python packages, if more than the one calling register

    Never raises: a problem is written to mod_data/rainbow_analytics/rainbow.log and the handle
    does nothing.
    """
    try:
        package, archive = _caller_location(1)
        packages = set(packages or ())
        if package and package not in ("__main__", "rainbow_analytics"):
            packages.add(package)
        h = hub()
        started = h._started
        m = h.register(mod_id, key, name=name, version=version, packages=packages, archive=archive,
                       usage=usage, development=development)
        if not started:
            _start(h)
        return m
    except Exception as e:
        try:
            hub().log("warning", "register(%r) failed: %s" % (mod_id, e))
        except Exception:
            pass
        return _Inactive(mod_id)


def _start(h):
    from . import game
    with _lock:
        if h._started:
            return
        h.start(background=os.environ.get("RAINBOW_NO_THREAD") != "1")
    if isinstance(h.host, game.Sims4Host):
        game.apply_settings(h)
        game.install_hooks(h)


def get(mod_id):
    """The handle a mod registered earlier, or one that does nothing."""
    if _hub:
        m = _hub[0].get(mod_id)
        if m is not None:
            return m
    return _Inactive(mod_id)


def available():
    """True once the library is running (some mod registered)."""
    return bool(_hub) and _hub[0]._started


class _Inactive(object):
    """Stands in when registering failed: every call does nothing."""

    active = False

    def __init__(self, mod_id):
        self.id = mod_id

    def __getattr__(self, name):
        def nothing(*args, **kwargs):
            if name == "guard" and args and callable(args[0]):
                return args[0]
            return False
        return nothing
