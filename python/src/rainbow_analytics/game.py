"""The Sims 4 side of Rainbow Analytics: where files live, which script mods are installed, how
the game reports exceptions, and the in-game notice, question and cheat commands.

Everything that touches the game's own modules imports them inside a function and is wrapped, so
a game patch that renames something costs one feature (logged to rainbow.log), never the game.

How errors are caught: the game logs every Python exception it survives through
sims4.log.exception (module function and Logger method). That is what writes lastException.txt,
and what Better Exceptions and MC Command Center read too. Rainbow wraps both, looks at the
traceback (and the stack that logged it), and reports the error to each registered mod whose
code is in it. Mods that log through the Sims 4 Community Library's exception handler are covered
by a wrapper on that handler.

Part of Rainbow Analytics for The Sims 4 (python/ in ChromaGolem/rainbow-mods). MIT License.
"""

import os
import re
import sys
import threading
import time
import zipfile
import binascii

from . import core

VERSION = "0.1.0"
SDK_VERSION = "rainbow-sims4 " + VERSION
DATA_FOLDER = "rainbow_analytics"
SETTINGS_FILE = "settings.cfg"
LOG_FILE = "rainbow.log"

SETTINGS_TEXT = """# Rainbow Analytics for The Sims 4: what this PC sends to the authors of mods that use it.
# Change a line and restart the game, or use the cheat console (Ctrl+Shift+C):
#   rainbow.off  /  rainbow.on  /  rainbow.usage off  /  rainbow.status
#
# crash_reports: errors caused by those mods, with the game version and your installed packs.
crash_reports = {crash_reports}
# usage_stats: counts the mods choose to send (for example which of their settings are used).
usage_stats = {usage_stats}
# share_mod_list: the names of your other script mods (.ts4script files), to spot conflicts.
share_mod_list = {share_mod_list}
# ask_before_sending: ask in game before anything is sent, instead of sending automatically.
ask_before_sending = {ask_before_sending}
# development: for mod authors. Your own play sessions go to a separate Development view.
development = {development}
"""

DEFAULT_SETTINGS = {"crash_reports": True, "usage_stats": True, "share_mod_list": True,
                    "ask_before_sending": False, "development": False}

NOTICE_TITLE = "Rainbow Analytics"


def _onoff(value):
    return "on" if value else "off"


def parse_settings(text):
    out = {}
    for line in (text or "").splitlines():
        line = line.strip()
        if not line or line.startswith("#") or "=" not in line:
            continue
        key, _, value = line.partition("=")
        key, value = key.strip().lower(), value.strip().lower()
        if key in DEFAULT_SETTINGS:
            out[key] = value in ("on", "true", "yes", "1")
    return out


def _distribution_mode():
    """'ask' in the Nexus Mods download (distribution.txt says so), else 'notice'."""
    try:
        import pkgutil
        data = pkgutil.get_data(__package__, "distribution.txt")
        if data and b"ask" in data.lower():
            return "ask"
    except Exception:
        pass
    return "notice"


def _own_location():
    """The .ts4script this library was loaded from, or this file's folder when unpacked."""
    loader = globals().get("__loader__")
    archive = getattr(loader, "archive", None)
    if archive:
        return archive
    return os.path.dirname(os.path.abspath(__file__))


def find_user_folder(start):
    """'Documents/Electronic Arts/The Sims 4': the folder above Mods/."""
    path = os.path.abspath(start)
    for _ in range(8):
        parent = os.path.dirname(path)
        if os.path.basename(path).lower() == "mods":
            return parent
        if parent == path:
            break
        path = parent
    home = os.path.expanduser("~")
    for candidate in (os.path.join(home, "Documents", "Electronic Arts", "The Sims 4"),
                      os.path.join(home, "OneDrive", "Documents", "Electronic Arts", "The Sims 4")):
        if os.path.isdir(candidate):
            return candidate
    return None


def read_game_version(user_folder):
    """The version from GameVersion.txt (binary bytes before the text), e.g. '1.111.102.1030'."""
    try:
        with open(os.path.join(user_folder, "GameVersion.txt"), "rb") as f:
            m = re.search(rb"\d+\.\d+\.\d+\.\d+", f.read(256))
        return m.group(0).decode("ascii") if m else None
    except Exception:
        return None


def script_mod_version(path):
    """A short, stable fingerprint of a .ts4script: the CRCs of the files inside it. It changes
    when the mod is updated, and not when the file is copied."""
    try:
        with zipfile.ZipFile(path) as z:
            names = sorted((i.filename, i.CRC) for i in z.infolist())
        raw = "\n".join("%s:%08x" % pair for pair in names).encode("utf-8")
        return "crc-%08x" % (binascii.crc32(raw) & 0xFFFFFFFF)
    except Exception:
        return "0"


def list_script_mods(mods_folder, limit=core.MAX_MODS):
    """Every .ts4script the game loads: in Mods/ or one folder down (the game goes no deeper)."""
    out = []
    if not mods_folder or not os.path.isdir(mods_folder):
        return out
    try:
        entries = sorted(os.listdir(mods_folder))
    except OSError:
        return out
    paths = []
    for name in entries:
        full = os.path.join(mods_folder, name)
        if name.lower().endswith(".ts4script") and os.path.isfile(full):
            paths.append(full)
        elif os.path.isdir(full):
            try:
                for inner in sorted(os.listdir(full)):
                    if inner.lower().endswith(".ts4script"):
                        paths.append(os.path.join(full, inner))
            except OSError:
                continue
    own = _own_location()
    for full in paths[:limit]:
        mod_id = os.path.splitext(os.path.basename(full))[0]
        if os.path.normcase(full) == os.path.normcase(own) or mod_id.lower() == "rainbow_analytics":
            out.append({"id": "rainbow_analytics", "version": VERSION, "path": full})
        else:
            out.append({"id": mod_id, "version": script_mod_version(full), "path": full})
    return out


class Sims4Host(object):
    """The adapter core.Hub talks to."""

    sdk_version = SDK_VERSION
    loader = "ts4script"
    host_game = "the-sims-4"

    def __init__(self, user_folder=None, server=None, transport=None, distribution=None):
        self.user_folder = user_folder or find_user_folder(_own_location())
        base = self.user_folder or os.path.join(os.path.expanduser("~"), ".rainbow_analytics_sims4")
        self.data_folder = os.path.join(base, "mod_data", DATA_FOLDER)
        self.mods_folder = os.path.join(self.user_folder, "Mods") if self.user_folder else None
        self.server = server or os.environ.get("RAINBOW_SERVER") or core.DEFAULT_SERVER
        self._transport = transport
        self._log_lines = []
        self._log_lock = threading.Lock()
        self.settings = dict(DEFAULT_SETTINGS)
        distribution = distribution or _distribution_mode()
        if distribution == "ask":
            self.settings["ask_before_sending"] = True
        self.settings.update(parse_settings(self.read(SETTINGS_FILE)))
        self.mode = "ask" if self.settings["ask_before_sending"] else "notice"
        self.save_settings()
        self._version = None

    # files

    def _path(self, name):
        return os.path.join(self.data_folder, name)

    def read(self, name):
        try:
            with open(self._path(name), "r", encoding="utf-8") as f:
                return f.read()
        except (OSError, IOError):
            return None

    def write(self, name, text):
        os.makedirs(self.data_folder, exist_ok=True)
        tmp = self._path(name + ".tmp")
        with open(tmp, "w", encoding="utf-8") as f:
            f.write(text)
        os.replace(tmp, self._path(name))

    def save_settings(self):
        try:
            self.write(SETTINGS_FILE, SETTINGS_TEXT.format(**{k: _onoff(v) for k, v in self.settings.items()}))
        except Exception:
            pass

    def log(self, level, text):
        line = "%s %-7s %s" % (time.strftime("%Y-%m-%d %H:%M:%S"), level, text)
        with self._log_lock:
            self._log_lines.append(line)
            del self._log_lines[:-300]
            try:
                self.write(LOG_FILE, "\n".join(self._log_lines) + "\n")
            except Exception:
                pass

    # facts

    def now(self):
        return time.time()

    def device(self):
        if sys.platform.startswith("win"):
            try:
                v = sys.getwindowsversion()
                version = "windows %d.%d.%d" % (v.major, v.minor, v.build)
            except Exception:
                version = "windows 0.0.0"
            return {"platform": "windows", "os_version": version, "device": "pc", "manufacturer": "unknown",
                    "engine_version": "python " + sys.version.split()[0]}
        if sys.platform == "darwin":
            try:
                import platform
                version = "mac_osx " + (platform.mac_ver()[0] or "0.0")
            except Exception:
                version = "mac_osx 0.0"
            return {"platform": "mac_osx", "os_version": version, "device": "mac", "manufacturer": "apple",
                    "engine_version": "python " + sys.version.split()[0]}
        return {"platform": "linux", "os_version": "linux 0.0.0", "device": "pc", "manufacturer": "unknown",
                "engine_version": "python " + sys.version.split()[0]}

    def host_game_version(self):
        if self._version is None:
            self._version = (read_game_version(self.user_folder) if self.user_folder else None) or "unknown"
        return self._version

    def loader_version(self):
        return sys.version.split()[0]

    def development(self):
        return self.settings.get("development", False)

    def mods(self):
        if not self.settings.get("share_mod_list", True):
            return []
        return list_script_mods(self.mods_folder)

    def context(self):
        """Facts added to every error: the packs installed (expansions decide which code runs)."""
        out = {}
        try:
            import sims4.common
            packs = sorted(str(getattr(p, "name", p)) for p in sims4.common.get_available_packs())
            out["packs"] = [p for p in packs if p != "BASE_GAME"][:50]
        except Exception:
            pass
        return out

    def post(self, url, body):
        if self._transport is None:
            from .transport import Transport
            self._transport = Transport(user_agent="RainbowAnalytics-Sims4/" + VERSION)
        return self._transport.post(url, body)


# ─── Exception hooks ───────────────────────────────────────

_reentry = threading.local()
_installed = []


def _skip_frame(f):
    return f.package in ("rainbow_analytics",) or f.module in ("sims4.log",)


def capture_logged_exception(hub, exc, message, outer_frame, owner=None):
    """What the sims4.log.exception wrappers call. exc may be None (a log with only a message)."""
    if getattr(_reentry, "busy", False):
        return
    _reentry.busy = True
    try:
        stack = [f for f in core.frames_from_stack(outer_frame) if not _skip_frame(f)] if outer_frame else []
        tb_frames = []
        if exc is not None and getattr(exc, "__traceback__", None) is not None:
            tb_frames = core.frames_from_traceback(exc.__traceback__)
            # the traceback starts at the frame that caught the exception, which the stack also has
            if stack and tb_frames and stack[-1].filename == tb_frames[0].filename and stack[-1].function == tb_frames[0].function:
                stack = stack[:-1]
        frames = stack + tb_frames
        if exc is not None:
            text = "%s: %s" % (type(exc).__name__, exc)
            if message and str(message) not in text:
                text = str(message) + "\n" + text
        else:
            text = str(message or "error")
        hub.report_error(text, frames, fields={"logged_by": str(owner)} if owner else None)
    except Exception as e:
        hub.log("warning", "couldn't read an exception: %s" % e)
    finally:
        _reentry.busy = False


def _format_message(args):
    if not args:
        return ""
    message = args[0]
    try:
        return str(message) % tuple(args[1:]) if len(args) > 1 else str(message)
    except Exception:
        return str(message)


def install_hooks(hub):
    """Wraps the game's exception logging, the zone load, and adds the cheat commands."""
    if _installed:
        return
    _installed.append(hub)
    _hook_sims4_log(hub)
    _hook_zone(hub)
    _add_commands(hub)


def _hook_sims4_log(hub):
    try:
        import sims4.log as slog
    except Exception as e:
        hub.log("info", "sims4.log isn't available (%s); only rb.error reports will be sent" % e)
        return
    original = getattr(slog, "exception", None)
    if callable(original) and not getattr(original, "_rainbow", False):
        def exception(group, *args, **kwargs):
            try:
                exc = kwargs.get("exc") or sys.exc_info()[1]
                capture_logged_exception(hub, exc, _format_message(args), sys._getframe(1), kwargs.get("owner"))
            except Exception:
                pass
            return original(group, *args, **kwargs)
        exception._rainbow = True
        slog.exception = exception
    logger_class = getattr(slog, "Logger", None)
    method = getattr(logger_class, "exception", None) if logger_class else None
    if callable(method) and not getattr(method, "_rainbow", False):
        def logger_exception(self, *args, **kwargs):
            try:
                exc = kwargs.get("exc") or sys.exc_info()[1]
                capture_logged_exception(hub, exc, _format_message(args), sys._getframe(1),
                                         kwargs.get("owner") or getattr(self, "default_owner", None))
            except Exception:
                pass
            return method(self, *args, **kwargs)
        logger_exception._rainbow = True
        logger_class.exception = logger_exception
    hub.log("info", "watching sims4.log exceptions")


def _hook_s4cl(hub):
    """Mods built on the Sims 4 Community Library log caught errors through its handler."""
    try:
        from sims4communitylib.exceptions.common_exceptions_handler import CommonExceptionHandler
    except Exception:
        return
    original = CommonExceptionHandler.__dict__.get("log_exception")
    fn = getattr(original, "__func__", None)
    if fn is None or getattr(fn, "_rainbow", False):
        return

    def log_exception(*args, **kwargs):
        try:
            exc = kwargs.get("exception")
            if exc is None:
                exc = next((a for a in args if isinstance(a, BaseException)), None)
            message = kwargs.get("exception_message") or (args[1] if len(args) > 1 and isinstance(args[1], str) else "")
            capture_logged_exception(hub, exc, message, sys._getframe(1))
        except Exception:
            pass
        return fn(*args, **kwargs)
    log_exception._rainbow = True
    CommonExceptionHandler.log_exception = staticmethod(log_exception)
    hub.log("info", "watching Sims 4 Community Library exceptions")


# ─── Zone load: notice, question, breadcrumbs ──────────────


def _hook_zone(hub):
    try:
        from zone import Zone
    except Exception as e:
        hub.log("info", "zone isn't available (%s); no in-game notice" % e)
        return
    original = getattr(Zone, "on_loading_screen_animation_finished", None)
    if not callable(original) or getattr(original, "_rainbow", False):
        return

    def on_loading_screen_animation_finished(self, *args, **kwargs):
        result = original(self, *args, **kwargs)
        try:
            on_zone_ready(hub)
        except Exception as e:
            hub.log("warning", "zone ready: %s" % e)
        return result
    on_loading_screen_animation_finished._rainbow = True
    Zone.on_loading_screen_animation_finished = on_loading_screen_animation_finished


_first_zone = []


def on_zone_ready(hub):
    if not _first_zone:
        _first_zone.append(True)
        _hook_s4cl(hub)  # every mod is imported by now
    hub.log_breadcrumb("lot loaded")
    if hub.needs_notice():
        show_notice(hub)
    elif hub.needs_answer() and (hub.state.get("held") or not hub.state.get("asked_once")):
        ask(hub)


def _raw(text):
    from sims4.localization import LocalizationHelperTuning
    return lambda *_, **__: LocalizationHelperTuning.get_raw_text(text)


def _owner():
    try:
        import services
        return services.active_sim_info()
    except Exception:
        return None


def _ok_cancel(title, body, ok, cancel, done):
    from ui.ui_dialog import UiDialogOkCancel
    dialog = UiDialogOkCancel.TunableFactory().default(_owner(), title=_raw(title), text=_raw(body),
                                                     text_ok=_raw(ok), text_cancel=_raw(cancel))
    dialog.add_listener(lambda d: done(bool(d.accepted)))
    dialog.show_dialog()


def notice_text(hub):
    d = hub.describe()
    return ("These mods send their authors a report when they cause an error, so they can fix it: %s.\n\n"
            "%s\n\n%s\n\nTo turn this off, choose Turn off, type rainbow.off in the cheat console, or set "
            "crash_reports = off in The Sims 4/mod_data/rainbow_analytics/settings.cfg."
            % (", ".join(d["mods"]), d["sent"], d["never"]))


def show_notice(hub):
    def done(accepted):
        if not accepted:
            set_switch(hub, crash_reports=False)
            hub.log("info", "the player turned crash reports off from the notice")
    try:
        _ok_cancel(NOTICE_TITLE, notice_text(hub), "Got it", "Turn off", done)
        hub.mark_notice_shown()
        hub.log("info", "showed the one-time notice")
    except Exception as e:
        hub.log("warning", "couldn't show the notice (%s); will try again on the next lot load" % e)


def ask(hub):
    d = hub.describe()
    held = hub.held_reports()
    lead = ("%d error report%s from %s %s waiting." % (len(held), "" if len(held) == 1 else "s",
                                                      ", ".join(sorted(set(n for r in held for n in r["mods"] or []))),
                                                      "is" if len(held) == 1 else "are")) if held else ""
    body = ("%s Send error reports to the authors of these mods, now and when they cause errors later? %s\n\n%s\n\n%s\n\n"
            "You can change this any time: rainbow.on / rainbow.off in the cheat console."
            % (lead, ", ".join(d["mods"]), d["sent"], d["never"])).strip()

    def done(accepted):
        set_switch(hub, crash_reports=bool(accepted))
    hub.state["asked_once"] = True
    _ok_cancel(NOTICE_TITLE, body, "Send", "Don't send", done)


def set_switch(hub, crash_reports=None, usage_stats=None, development=None):
    host = hub.host
    if crash_reports is not None:
        host.settings["crash_reports"] = bool(crash_reports)
    if usage_stats is not None:
        host.settings["usage_stats"] = bool(usage_stats)
    if development is not None:
        host.settings["development"] = bool(development)
    host.save_settings()
    hub.set_consent(crashes=crash_reports, usage=usage_stats)


def apply_settings(hub):
    """settings.cfg wins over what the player chose in game earlier: it's the off switch."""
    s = hub.host.settings
    if not s.get("crash_reports", True):
        hub.set_consent(crashes=False)
    elif hub.state.get("crashes") is False and hub.mode == "notice":
        hub.set_consent(crashes=True)
    if not s.get("usage_stats", True):
        hub.set_consent(usage=False)
    elif hub.state.get("usage") is False and hub.mode == "notice":
        hub.set_consent(usage=True)


# ─── Cheat commands ────────────────────────────────────────


def status_lines(hub):
    c = hub.consent()
    lines = ["Rainbow Analytics %s (%s mode)" % (VERSION, c["mode"]),
             "crash reports: %s, usage stats: %s, development: %s" % (_onoff(c["crashes"]), _onoff(c["usage"]),
                                                                    _onoff(hub.host.development())),
             "mods using it: %s" % (", ".join("%s %s%s" % (m.id, m.version, "" if m.valid_key else " (no key)")
                                              for m in (hub.mods[i] for i in hub.order)) or "none"),
             "waiting to send: %d" % hub.queued_count()]
    if hub.blocked:
        lines.append("not sending this session: " + hub.blocked)
    return lines


def _add_commands(hub):
    try:
        import sims4.commands
    except Exception:
        return
    live = sims4.commands.CommandType.Live

    def out(connection):
        return sims4.commands.CheatOutput(connection)

    @sims4.commands.Command("rainbow.status", command_type=live)
    def rainbow_status(_connection=None):
        for line in status_lines(hub):
            out(_connection)(line)

    @sims4.commands.Command("rainbow.off", command_type=live)
    def rainbow_off(_connection=None):
        set_switch(hub, crash_reports=False)
        out(_connection)("Rainbow Analytics is off: nothing is sent. rainbow.on turns it back on.")

    @sims4.commands.Command("rainbow.on", command_type=live)
    def rainbow_on(_connection=None):
        set_switch(hub, crash_reports=True)
        out(_connection)("Rainbow Analytics is on: mods using it get reports of the errors they cause.")

    @sims4.commands.Command("rainbow.usage", command_type=live)
    def rainbow_usage(value="", _connection=None):
        if str(value).lower() in ("on", "off"):
            set_switch(hub, usage_stats=str(value).lower() == "on")
        out(_connection)("usage stats: %s" % _onoff(hub.consent()["usage"]))

    @sims4.commands.Command("rainbow.dev", command_type=live)
    def rainbow_dev(value="", _connection=None):
        if str(value).lower() in ("on", "off"):
            set_switch(hub, development=str(value).lower() == "on")
        out(_connection)("development: %s (your sessions go to the Development view while on)" % _onoff(hub.host.development()))

    @sims4.commands.Command("rainbow.test", command_type=live)
    def rainbow_test(mod_id="", _connection=None):
        m = hub.get(mod_id) or (hub.mods[hub.order[0]] if len(hub.order) == 1 else None)
        if m is None:
            out(_connection)("rainbow.test <mod id>: one of %s" % ", ".join(hub.order))
            return
        if not hub.host.development():
            out(_connection)("Turn on rainbow.dev first, so the test goes to the Development view.")
            return
        sent = m.error("Rainbow test error from the cheat console")
        out(_connection)("test error for %s %s" % (m.id, "queued" if sent else "not sent (reports are off?)"))
