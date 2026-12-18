"""The game-independent core of Rainbow Analytics for The Sims 4.

One Hub per game install, shared by every mod that registers. It keeps:
  - one random install id (never an EA id, Origin/EA app name, Sim names or save data)
  - one consent state: "notice" (crash reports on; the player is told once and can switch them
    off) or "ask" (nothing is sent until the player says yes)
  - one offline queue on disk, sent in batches from a background thread, with backoff and the
    server's per-install rate limits
  - error attribution: an error goes to a mod only when that mod's code is in the traceback
  - the list of loaded script mods, sent once per change, and its modpack hash on every event
  - user names, e-mail addresses and home folders scrubbed out of messages and tracebacks

It follows the same rules as the Lua and C# mod libraries (rainbow_core.lua, RainbowModCore) and
sends the same events to the same collector. game.py connects it to the game; transport.py sends.

Part of Rainbow Analytics for The Sims 4 (sdk/mods/sims4). MIT License, Chroma Golem Inc.
"""

import json
import math
import os
import re
import threading
import time
import uuid

from . import crypto

DEFAULT_SERVER = "https://rainbowanalytics.gg"
MOD_KEY = re.compile(r"^rbm_[0-9a-f]{32}$")

FLUSH_INTERVAL = 15
MAX_BATCH = 200
MAX_QUEUED_PER_MOD = 1000
MAX_MESSAGE = 8192
MAX_FIELD_STRING = 256
MAX_FIELDS = 40
MAX_ERRORS_PER_MOD_PER_SESSION = 25
MAX_HELD_REPORTS = 5
HEARTBEAT_INTERVAL = 60
MAX_BACKOFF = 600
MAX_LOG_CRUMBS = 30
MAX_NOTE_CRUMBS = 20
MAX_MODS = 500
PROGRESSION = {"start": "Start", "complete": "Complete", "fail": "Fail"}
SEVERITIES = ("debug", "info", "warning", "error", "critical")
FIELD_NAME = re.compile(r"^[A-Za-z0-9_]{1,64}$")
TRACK_NAME = re.compile(r"^[a-z][a-z0-9_]{0,63}$")


# ─── Small helpers ─────────────────────────────────────────


def truncate(text, n):
    """At most n bytes of UTF-8, never cutting a character in half."""
    text = str(text)
    raw = text.encode("utf-8", "replace")
    if len(raw) <= n:
        return text
    return raw[:n].decode("utf-8", "ignore")


def is_number(v):
    return isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(v)


_SCRUBS = [
    (re.compile(r"([A-Za-z]:[\\/]+Users[\\/]+)[^\\/\r\n\"':]+", re.I), r"\1<user>"),
    (re.compile(r"([A-Za-z]:[\\/]+Documents and Settings[\\/]+)[^\\/\r\n\"':]+", re.I), r"\1<user>"),
    (re.compile(r"(/Users/)[^/\r\n\"':]+", re.I), r"\1<user>"),
    (re.compile(r"(/home/)[^/\r\n\"':]+"), r"\1<user>"),
    (re.compile(r"(/var/home/)[^/\r\n\"':]+"), r"\1<user>"),
    # OneDrive moves Documents (and so the Sims 4 folder) under the account's name
    (re.compile(r"(OneDrive - )[^\\/\r\n\"':]+", re.I), r"\1<org>"),
    (re.compile(r"7656119\d{10}"), "<steamid>"),
    (re.compile(r"[\w.%+-]+@[\w-]+\.[\w.-]+"), "<email>"),
]


def scrub(text):
    """Home folders, Steam ids and e-mail addresses out of anything about to be queued."""
    text = str(text if text is not None else "")
    for pattern, repl in _SCRUBS:
        text = pattern.sub(repl, text)
    return text


def clean_mods(mods):
    out, seen = [], set()
    for m in mods or ():
        try:
            mod_id = truncate(str(m["id"]).strip(), 128)
        except (KeyError, TypeError):
            continue
        if not mod_id:
            continue
        version = truncate(str(m.get("version") or "0").strip(), 64) or "0"
        line = mod_id.lower() + "@" + version
        if line in seen:
            continue
        seen.add(line)
        out.append({"id": mod_id, "version": version})
        if len(out) >= MAX_MODS:
            break
    return out


def modpack_lines(mods):
    return sorted(set(str(m["id"]).lower() + "@" + str(m["version"]) for m in mods))


def modpack_hash(mods):
    """First 16 hex of SHA-256 over sorted, de-duplicated "lowercase id@version" lines."""
    text = "\n".join(modpack_lines(mods))
    return crypto.sha256(text.encode("utf-8")).hex()[:16]


def clean_fields(fields, log=None):
    out = {}
    if not isinstance(fields, dict):
        return out
    for k in sorted(fields, key=str):
        if len(out) >= MAX_FIELDS:
            break
        v = fields[k]
        if not isinstance(k, str) or not FIELD_NAME.match(k):
            if log:
                log("warning", "field name '%s' isn't [A-Za-z0-9_]{1,64}" % (k,))
            continue
        if isinstance(v, bool):
            out[k] = v
        elif is_number(v):
            out[k] = v
        elif isinstance(v, str):
            out[k] = truncate(scrub(v), MAX_FIELD_STRING)
        elif isinstance(v, (list, tuple)):
            items = [truncate(str(i), MAX_FIELD_STRING) for i in v if isinstance(i, str) or is_number(i)][:50]
            if items:
                out[k] = items
        elif log:
            log("warning", "field '%s' must be a string, number, boolean or list" % k)
    return out


def _event_id(event_id, max_parts=5):
    parts = [truncate(p.strip(), 64) for p in str(event_id or "").split(":") if p.strip()]
    if not parts or len(parts) > max_parts:
        return None
    return ":".join(parts)


# ─── Frames and attribution ────────────────────────────────


class Frame(object):
    """One traceback frame: the module it ran in, its file, and the .ts4script it came from."""

    __slots__ = ("module", "filename", "line", "function", "archive")

    def __init__(self, module, filename, line, function, archive=None):
        self.module = module or ""
        self.filename = filename or ""
        self.line = line or 0
        self.function = function or ""
        self.archive = archive

    @property
    def package(self):
        return self.module.split(".", 1)[0]


def _norm(path):
    return os.path.normcase(os.path.normpath(path)) if path else None


def frames_from_traceback(tb):
    """Frames of a traceback object, outermost first."""
    out = []
    while tb is not None:
        frame = tb.tb_frame
        out.append(_frame_of(frame, tb.tb_lineno))
        tb = tb.tb_next
    return out


def frames_from_stack(frame, limit=40):
    """Frames from frame outwards (the caller chain), outermost first."""
    out = []
    while frame is not None and len(out) < limit:
        out.append(_frame_of(frame, frame.f_lineno))
        frame = frame.f_back
    out.reverse()
    return out


def _frame_of(frame, line):
    g = frame.f_globals
    loader = g.get("__loader__")
    archive = getattr(loader, "archive", None)
    return Frame(g.get("__name__"), frame.f_code.co_filename, line, frame.f_code.co_name, archive)


_TEXT_FRAME = re.compile(r'File "([^"]+)", line (\d+), in (\S+)')


def frames_from_text(text):
    """Frames parsed out of a formatted traceback (logs that only have text)."""
    return [Frame("", m.group(1), int(m.group(2)), m.group(3)) for m in _TEXT_FRAME.finditer(text or "")]


def format_frames(frames):
    lines = []
    for f in frames:
        lines.append('  File "%s", line %d, in %s' % (f.filename, f.line, f.function))
    return "\n".join(lines)


# ─── The hub ───────────────────────────────────────────────


class Hub(object):
    """host: the game adapter (game.Sims4Host, or a fake in tests). It provides sdk_version,
    loader, host_game, mode, server, read(name), write(name, text), log(level, text), now(),
    device(), mods(), host_game_version(), loader_version(), development(), context(),
    and post(url, body) -> (status, text, headers) for the sender thread."""

    def __init__(self, host):
        self.host = host
        self.mode = "ask" if getattr(host, "mode", "notice") == "ask" else "notice"
        self.server = getattr(host, "server", None) or DEFAULT_SERVER
        self.lock = threading.RLock()
        self.mods = {}
        self.order = []
        self.state = {}
        self.queues = {}
        self.session_active = False
        self.session_id, self.session_num, self.session_start = "", 0, 0
        self.mod_list, self.modpack_hash, self.mods_signature = [], None, ""
        self._log_crumbs = []
        self._started = False
        self._dirty = False
        self._since_heartbeat = 0
        self._thread = None
        self._stop = threading.Event()
        self.blocked = None  # why sending stopped for this session (e.g. a privacy mod refused sockets)

    # ── plumbing ──

    def log(self, level, text):
        try:
            self.host.log(level, "[Rainbow] " + str(text))
        except Exception:
            pass

    def now(self):
        return self.host.now()

    def new_uuid(self):
        return str(uuid.UUID(bytes=crypto.random_bytes(16), version=4))

    def _read(self, name):
        try:
            return self.host.read(name)
        except Exception:
            return None

    def _write(self, name, text):
        try:
            self.host.write(name, text)
        except Exception as e:
            self.log("warning", "couldn't save %s: %s" % (name, e))

    def save_state(self):
        with self.lock:
            self._write("state.json", json.dumps(self.state, sort_keys=True))

    def save_queue(self):
        with self.lock:
            lines = []
            for key in sorted(self.queues):
                for text in self.queues[key]["events"]:
                    lines.append(key + "\t" + text)
            self._dirty = False
        self._write("queue.txt", "\n".join(lines))

    def _load_queue(self):
        text = self._read("queue.txt")
        if not isinstance(text, str):
            return
        for line in text.split("\n"):
            key, sep, event = line.partition("\t")
            if sep and MOD_KEY.match(key) and event.startswith("{"):
                self._queue(key)["events"].append(event)

    def _queue(self, key):
        q = self.queues.get(key)
        if q is None:
            q = {"events": [], "in_flight": 0, "failures": 0, "next_try": 0, "paused_until": 0, "warned": False}
            self.queues[key] = q
        return q

    def queued_count(self, key=None):
        with self.lock:
            if key:
                return len(self.queues.get(key, {}).get("events", ()))
            return sum(len(q["events"]) for q in self.queues.values())

    # ── lifecycle ──

    def start(self, background=True):
        with self.lock:
            if self._started:
                return
            self._started = True
            try:
                state = json.loads(self._read("state.json") or "{}")
            except ValueError:
                state = {}
            self.state = state if isinstance(state, dict) else {}
            if not isinstance(self.state.get("install_id"), str) or not self.state["install_id"]:
                self.state["install_id"] = self.new_uuid()
            if not isinstance(self.state.get("held"), list):
                self.state["held"] = []
            self._load_queue()
            self._recover_unfinished_session()
            self.refresh_mods()
            self.session_num = int(self.state.get("session_num") or 0) + 1
            self.state["session_num"] = self.session_num
            self.session_id = self.new_uuid()
            self.session_start = self.now()
            self.session_active = True
            self.state["open_session"] = {"id": self.session_id, "num": self.session_num, "start": self.session_start,
                                          "last": self.session_start, "keys": {}}
            for mod_id in self.order:
                self._start_mod_session(self.mods[mod_id])
            self.save_state()
        if background:
            self._thread = threading.Thread(target=self._run, name="RainbowAnalytics", daemon=True)
            self._thread.start()

    def _run(self):
        while not self._stop.wait(FLUSH_INTERVAL):
            try:
                self.tick(FLUSH_INTERVAL)
            except Exception as e:  # never let the sender thread die
                self.log("warning", "sender: %s" % e)

    def tick(self, dt):
        self._since_heartbeat += dt
        if self._since_heartbeat >= HEARTBEAT_INTERVAL and self.session_active:
            self._since_heartbeat = 0
            with self.lock:
                if self.state.get("open_session"):
                    self.state["open_session"]["last"] = self.now()
            self.save_state()
        if self._dirty:
            self.save_queue()
        self.flush()

    def _recover_unfinished_session(self):
        """A game that was killed (or crashed natively) never sent its session end: send it now,
        with the length up to the last heartbeat."""
        open_session = self.state.pop("open_session", None)
        if not isinstance(open_session, dict) or not isinstance(open_session.get("keys"), dict):
            return
        if not self._crashes_allowed():
            return
        for key, build in open_session["keys"].items():
            if MOD_KEY.match(key):
                e = {
                    "v": 2, "category": "session_end", "event_uuid": self.new_uuid(),
                    "user_id": self.state["install_id"], "client_ts": int(open_session.get("last") or self.now()),
                    "session_id": str(open_session.get("id") or ""), "session_num": int(open_session.get("num") or 0),
                    "sdk_version": self.host.sdk_version, "build": build if isinstance(build, str) else "0",
                    "length": max(0, int((open_session.get("last") or 0) - (open_session.get("start") or 0))),
                }
                self._push(key, json.dumps(e))

    def refresh_mods(self):
        with self.lock:
            try:
                listed = list(self.host.mods() or [])
            except Exception:
                listed = []
            # A registered mod is listed under its own id and version, not its file
            registered = set(self.mods[i].archive for i in self.order if self.mods[i].archive)
            listed = [m for m in listed if not (isinstance(m, dict) and m.get("path") and _norm(m["path"]) in registered)]
            for mod_id in self.order:
                m = self.mods[mod_id]
                listed.append({"id": m.id, "version": m.version})
            self.mod_list = clean_mods(listed)
            self.modpack_hash = modpack_hash(self.mod_list)
            self.mods_signature = "\n".join(modpack_lines(self.mod_list))

    def shutdown(self, wait=2.0):
        """Ends the session for every mod and tries to send what's queued (the game is quitting)."""
        with self.lock:
            if not self.session_active:
                return
            self.session_active = False
            length = max(0, int(self.now() - self.session_start))
            for mod_id in self.order:
                m = self.mods[mod_id]
                e = m._new_event("session_end", None, crash_class=True)
                if e:
                    e["length"] = length
                    m._enqueue(e)
            self.state.pop("open_session", None)
        self.save_state()
        self.save_queue()
        self._stop.set()
        done = threading.Event()

        def final():
            try:
                self.flush(final=True)
            finally:
                done.set()

        threading.Thread(target=final, name="RainbowAnalyticsFinal", daemon=True).start()
        done.wait(wait)

    # ── consent ──

    def _crashes_allowed(self):
        crashes = self.state.get("crashes")
        if crashes is False:
            return False
        if self.mode == "ask":
            return crashes is True
        return True

    def _usage_allowed(self):
        if not self._crashes_allowed():
            return False
        usage = self.state.get("usage")
        if usage is False:
            return False
        if self.mode == "ask":
            return usage is True
        return True

    def consent(self):
        return {"mode": self.mode, "crashes": self._crashes_allowed(), "usage": self._usage_allowed(),
                "answered": self.state.get("crashes") is not None}

    def needs_answer(self):
        return self.mode == "ask" and self.state.get("crashes") is None and bool(self.order)

    def needs_notice(self):
        return (self.mode == "notice" and not self.state.get("notice_shown") and bool(self.order)
                and self._crashes_allowed())

    def mark_notice_shown(self):
        with self.lock:
            self.state["notice_shown"] = True
            self.state["notice_mods"] = list(self.order)
        self.save_state()

    def set_consent(self, crashes=None, usage=None):
        """True / False / None (leave as is). Crash reports off also stops usage events and throws
        away anything not sent yet."""
        with self.lock:
            was_allowed = self._crashes_allowed()
            if crashes is not None:
                self.state["crashes"] = bool(crashes)
            if usage is not None:
                self.state["usage"] = bool(usage)
            if crashes is True and usage is None and self.mode == "ask" and self.state.get("usage") is None:
                self.state["usage"] = False
            if not self._crashes_allowed():
                self.queues = {}
                self.state["held"] = []
                self._dirty = True
            elif not was_allowed:
                self._release_held()
                if self.session_active:
                    for mod_id in self.order:
                        self._start_mod_session(self.mods[mod_id], force=True)
        self.save_state()
        self.save_queue()

    def held_reports(self):
        return [{"mods": r.get("mods"), "summary": r.get("summary"), "at": r.get("at")} for r in self.state.get("held", [])]

    def _hold(self, report):
        self.state["held"].append(report)
        del self.state["held"][:-MAX_HELD_REPORTS]
        self.save_state()

    def _release_held(self):
        for report in self.state.get("held", []):
            for item in report.get("events", []):
                self._push(item["key"], item["event"])
        self.state["held"] = []
        self._dirty = True

    def describe(self):
        names = [self.mods[i].name for i in self.order]
        return {
            "mods": names,
            "sent": ("When one of these mods causes an error: the error and its traceback, the game version, "
                     "your installed packs, the names of your other script mods, your operating system, and a "
                     "random id made for this install. Mods that use it may also count things they choose, like "
                     "which of their settings are used."),
            "never": ("Never sent: your EA account, your name, your Sims, households or saves, your custom "
                      "content, or anything about other mods' errors."),
        }

    # ── registration ──

    def register(self, mod_id, key, name=None, version=None, packages=(), archive=None, usage=True,
                 development=None, sources=()):
        mod_id = str(mod_id or "").strip()
        if not mod_id:
            raise ValueError("rainbow_analytics.register: the mod id is missing")
        with self.lock:
            existing = self.mods.get(mod_id)
            if existing is not None:
                return existing
            m = RainbowMod(self, mod_id, str(key or "").strip(), name, version, packages, archive, usage, development, sources)
            if not m.valid_key:
                self.log("warning", "%s: '%s' isn't a mod key. Copy the rbm_ key from the mod's Keys & setup page "
                                    "on rainbowanalytics.gg; nothing is sent until then." % (m.id, m.key))
            self.mods[m.id] = m
            self.order.append(m.id)
            if self._started:
                self.refresh_mods()
                self._start_mod_session(m)
                self.save_state()
                if self.mode == "notice" and self.state.get("notice_shown") and m.id not in self.state.get("notice_mods", []):
                    # a newly installed Rainbow mod: tell the player again, naming it
                    self.state["notice_shown"] = False
            return m

    def get(self, mod_id):
        return self.mods.get(mod_id)

    def _start_mod_session(self, m, force=False):
        if m is None or (m._session_started and not force) or not self.session_active:
            return
        if self.state.get("open_session") is not None:
            self.state["open_session"]["keys"][m.key] = m.version
        e = m._new_event("user", None, crash_class=True)
        if e:
            m._session_started = True
            m._enqueue(e)

    # ── breadcrumbs ──

    def log_breadcrumb(self, message, level="info"):
        message = str(message or "").strip()
        if not message:
            return
        with self.lock:
            self._log_crumbs.append({"type": "log", "level": level, "message": truncate(scrub(message), 500), "at": self.now()})
            del self._log_crumbs[:-MAX_LOG_CRUMBS]

    def _breadcrumbs(self, m):
        crumbs = sorted(self._log_crumbs + m._notes, key=lambda c: c["at"])
        if not crumbs:
            return None
        t = self.now()
        out = []
        for c in crumbs:
            item = {"type": c["type"], "level": c["level"], "message": c["message"], "ago_ms": max(0, int(round((t - c["at"]) * 1000)))}
            if c.get("category"):
                item["category"] = c["category"]
            out.append(item)
        return out

    # ── errors ──

    def blame(self, frames, text=""):
        """The registered mods whose code is in these frames, the one nearest the error first."""
        found = []
        for mod_id in self.order:
            m = self.mods[mod_id]
            best = None
            for depth, f in enumerate(reversed(frames)):
                if m.owns(f):
                    best = depth
                    break
            if best is None and text and m.sources:
                lowered = text.replace("\\", "/").lower()
                for s in m.sources:
                    at = lowered.rfind(s)
                    if at >= 0:
                        best = 10000 + (len(lowered) - at)
                        break
            if best is not None:
                found.append((best, m))
        found.sort(key=lambda pair: pair[0])
        return [m for _, m in found]

    def report_error(self, message, frames=(), traceback_text="", mod=None, severity="error", fatal=False, fields=None):
        """An error from the game's exception logging (or a mod's own rb.error). Goes to every
        registered mod in the traceback and nowhere else. Returns how many mods it went to."""
        message = str(message or "error").strip()
        frames = list(frames or [])
        if not traceback_text and frames:
            traceback_text = format_frames(frames)
        if mod is not None:
            blamed = [mod]
        else:
            blamed = self.blame(frames, traceback_text if not frames else "")
        if not blamed:
            return 0
        text = message
        if traceback_text and traceback_text not in message:
            text = "Traceback (most recent call last):\n" + traceback_text + "\n" + message
        text = truncate(scrub(text), MAX_MESSAGE)
        summary = truncate(scrub(message.splitlines()[-1] if message else "error"), 200)
        count = 0
        with self.lock:
            held = {"mods": [], "summary": summary, "at": self.now(), "events": []}
            names = [m.id for m in blamed]
            for m in blamed:
                where = ""
                for f in reversed(frames):
                    if m.owns(f):
                        where = "%s:%d" % (f.function, f.line)
                        break
                dedupe = truncate(scrub(message), 500) + "|" + where
                if dedupe in m._errors or m._error_count >= MAX_ERRORS_PER_MOD_PER_SESSION:
                    continue
                m._errors.add(dedupe)
                m._error_count += 1
                extra = dict(fields or {})
                try:
                    extra.update(self.host.context() or {})
                except Exception:
                    pass
                if fatal:
                    extra["fatal"] = True
                if len(blamed) > 1:
                    extra["other_mods_in_stack"] = [n for n in names if n != m.id]
                e = m._new_event("error", extra, crash_class=True, typed=True)
                if not e:
                    continue
                e["severity"] = severity if severity in SEVERITIES else "error"
                e["message"] = text
                crumbs = self._breadcrumbs(m)
                if crumbs:
                    e["breadcrumbs"] = crumbs
                if self._crashes_allowed():
                    m._enqueue(e)
                    count += 1
                elif self.needs_answer() and m.valid_key:
                    held["mods"].append(m.name)
                    held["events"].append({"key": m.key, "event": json.dumps(e, sort_keys=True)})
                    count += 1
            if held["events"]:
                self._hold(held)
                self.pending_question = True
        return count

    # ── sending ──

    def events_url(self, key):
        return self.server.rstrip("/") + "/v2/" + key + "/events"

    def flush(self, final=False):
        if self.blocked:
            return
        now = self.now()
        for key in sorted(self.queues):
            with self.lock:
                q = self.queues.get(key)
                if q is None or not q["events"] or q["in_flight"]:
                    continue
                if not final and (now < q["next_try"] or now < q["paused_until"]):
                    continue
            self._send(key, q)
            if self.blocked:
                return

    def _send(self, key, q):
        while True:
            with self.lock:
                n = min(MAX_BATCH, len(q["events"]))
                if not n:
                    return
                batch = q["events"][:n]
                q["in_flight"] = n
            body = "[" + ",".join(batch) + "]"
            try:
                status, text, headers = self.host.post(self.events_url(key), body.encode("utf-8"))
            except Exception as e:
                status, text, headers = 0, "", {}
                if type(e).__name__ in ("PrivacyViolationException", "PrivacyException"):
                    # A privacy mod (o19's Privacy Protector) refuses network calls from every mod.
                    # Respect it: stop for this session instead of tripping its popup again.
                    self.blocked = "a privacy mod blocks network access"
                    self.log("info", "sending stopped: %s. Reports stay on this PC." % self.blocked)
                else:
                    self.log("info", "couldn't send (%s: %s); will try again later" % (type(e).__name__, e))
            if not self._on_sent(key, q, n, status, text, headers):
                return

    def _on_sent(self, key, q, n, status, text, headers):
        """Returns True when the next batch for this key can go right away."""
        now = self.now()
        with self.lock:
            q["in_flight"] = 0
            if status in (200, 400, 401, 403, 404, 413, 422):
                # delivered, or refused in a way a retry won't fix: either way these leave the queue
                del q["events"][:n]
                q["failures"] = 0
                q["next_try"] = 0
                self._dirty = True
                if status == 200:
                    wait = _retry_after(text, headers)
                    if wait and wait > 0:
                        q["paused_until"] = now + wait
                        self.log("info", "the server asked to wait %d seconds before sending more" % wait)
                        return False
                    return bool(q["events"])
                if status in (401, 403, 404) and not q["warned"]:
                    q["warned"] = True
                    self.log("warning", "Rainbow refused mod key %s (%d). Copy it again from the mod's Keys & setup page." % (key, status))
                elif status == 400:
                    self.log("warning", "Rainbow rejected some events: %s" % truncate(text or "", 300))
                return False
            q["failures"] += 1
            q["next_try"] = now + min(MAX_BACKOFF, FLUSH_INTERVAL * 2 ** min(q["failures"], 8))
            return False

    def _push(self, key, text):
        q = self._queue(key)
        if len(q["events"]) >= MAX_QUEUED_PER_MOD:
            del q["events"][0]
            if q["in_flight"]:
                q["in_flight"] -= 1
        q["events"].append(text)
        self._dirty = True


def _retry_after(text, headers):
    try:
        body = json.loads(text) if text else None
    except ValueError:
        body = None
    if isinstance(body, dict) and body.get("rate_limited"):
        try:
            return float(body.get("retry_after") or 60)
        except (TypeError, ValueError):
            return 60
    for k, v in (headers or {}).items():
        if k.lower() == "retry-after":
            try:
                return float(v)
            except (TypeError, ValueError):
                return None
    return None


# ─── A registered mod ──────────────────────────────────────


class RainbowMod(object):
    """What rainbow_analytics.register returns. Every method is safe to call at any time: it never
    raises into the mod's code and does nothing when the player hasn't allowed it."""

    def __init__(self, hub, mod_id, key, name, version, packages, archive, usage, development, sources):
        self.hub = hub
        self.id = truncate(mod_id, 128)
        self.key = key
        self.valid_key = bool(MOD_KEY.match(key))
        self.name = truncate(str(name or mod_id).strip(), 128)
        self.version = truncate(str(version or "0").strip(), 64) or "0"
        self.packages = set(p for p in (packages or ()) if p)
        self.archive = _norm(archive)
        self.usage = usage is not False
        self.development = development
        self.sources = [s.replace("\\", "/").lower() for s in (sources or ()) if s]
        if self.archive:
            self.sources.append(os.path.basename(self.archive).replace("\\", "/").lower())
        for p in self.packages:
            self.sources.append("/" + p.lower() + "/")
        self.fields = {}
        self._notes = []
        self._errors = set()
        self._error_count = 0
        self._sent_mods = None
        self._session_started = False

    def owns(self, frame):
        if frame.archive and self.archive and _norm(frame.archive) == self.archive:
            return True
        return bool(frame.module) and frame.package in self.packages

    def __repr__(self):
        return "<RainbowMod %s %s>" % (self.id, "active" if self.active else "inactive")

    @property
    def active(self):
        """Is anything sent for this mod right now?"""
        return self.valid_key and self.hub._crashes_allowed() and not self.hub.blocked

    def _new_event(self, category, fields, crash_class=False, typed=False):
        hub = self.hub
        if not self.valid_key:
            return None
        if crash_class:
            if not hub._crashes_allowed() and not (category == "error" and hub.needs_answer()):
                return None
        elif not (self.usage and hub._usage_allowed()):
            return None
        host = hub.host
        try:
            d = host.device() or {}
        except Exception:
            d = {}
        e = {
            "v": 2,
            "category": category,
            "event_uuid": hub.new_uuid(),
            "user_id": hub.state["install_id"],
            "client_ts": int(hub.now()),
            "sdk_version": host.sdk_version,
            "os_version": d.get("os_version") or "unknown 0.0.0",
            "manufacturer": d.get("manufacturer") or "unknown",
            "device": d.get("device") or "unknown",
            "platform": d.get("platform") or "unknown",
            "session_id": hub.session_id,
            "session_num": hub.session_num,
            "build": self.version,
            "loader": host.loader,
            "modpack_hash": hub.modpack_hash,
            "host_game": host.host_game,
            "mod_id": self.id,
        }
        if d.get("engine_version"):
            e["engine_version"] = d["engine_version"]
        for name, fn in (("host_game_version", host.host_game_version), ("loader_version", host.loader_version)):
            try:
                value = fn()
            except Exception:
                value = None
            if value:
                e[name] = truncate(value, 64)
        dev = self.development
        if dev is None:
            try:
                dev = host.development()
            except Exception:
                dev = False
        if dev:
            e["environment"] = "development"
        if self._sent_mods != hub.mods_signature or category == "user":
            e["mods"] = hub.mod_list
            self._sent_mods = hub.mods_signature
        if category not in ("user", "session_end"):
            custom = dict(self.fields)
            custom.update(clean_fields(fields, None if typed else hub.log))
            if custom:
                e["custom_fields"] = custom
        return e

    def _enqueue(self, e):
        if not e:
            return False
        with self.hub.lock:
            self.hub._push(self.key, json.dumps(e, sort_keys=True))
        return True

    def _safe(self, fn, *args):
        try:
            with self.hub.lock:
                return fn(*args)
        except Exception as e:
            self.hub.log("warning", "%s: %s" % (self.id, e))
            return False

    def set_fields(self, fields):
        """Fields sent with every usage event and error from this mod ({"difficulty": "hard"})."""
        self.fields = clean_fields(fields, self.hub.log)

    def event(self, event_id, value=None, fields=None):
        """A design event: rb.event("config:hard_mode", 1). Up to five ':' parts, an optional
        number, optional fields."""
        if isinstance(value, dict) and fields is None:
            value, fields = None, value

        def go():
            eid = _event_id(event_id)
            if not eid:
                self.hub.log("warning", "%s: event id '%s' needs 1 to 5 parts separated by ':'" % (self.id, event_id))
                return False
            e = self._new_event("design", fields)
            if not e:
                return False
            e["event_id"] = eid
            if is_number(value):
                e["value"] = value
            return self._enqueue(e)
        return self._safe(go)

    design = event

    def track(self, name, properties=None):
        """A named event with typed properties: rb.track("party_thrown", {"guests": 8})."""
        def go():
            if not isinstance(name, str) or not TRACK_NAME.match(name):
                self.hub.log("warning", "%s: event name '%s' must be lowercase letters, digits and _" % (self.id, name))
                return False
            e = self._new_event("event", properties)
            if not e:
                return False
            e["event_id"] = name
            return self._enqueue(e)
        return self._safe(go)

    def progression(self, status, p1, p2=None, p3=None, score=None):
        """rb.progression("complete", "career", "astronaut", score=10)"""
        def go():
            s = PROGRESSION.get(str(status or "").lower())
            if not s or p1 is None:
                self.hub.log("warning", '%s: progression needs "start", "complete" or "fail" and at least one name' % self.id)
                return False
            parts = [s]
            for p in (p1, p2, p3):
                if p is None or str(p) == "":
                    break
                parts.append(truncate(str(p).replace(":", "_").strip(), 64))
            e = self._new_event("progression", None)
            if not e:
                return False
            e["event_id"] = ":".join(parts)
            if is_number(score) and s != "Start":
                e["score"] = int(score)
            return self._enqueue(e)
        return self._safe(go)

    def breadcrumb(self, text, category=None):
        """Kept for this mod's next error, never sent on its own."""
        text = str(text or "").strip()
        if not text:
            return
        with self.hub.lock:
            note = {"type": "custom", "level": "info", "message": truncate(scrub(text), 500), "at": self.hub.now()}
            if category:
                note["category"] = truncate(str(category), 64)
            self._notes.append(note)
            del self._notes[:-MAX_NOTE_CRUMBS]

    def error(self, error, severity="error"):
        """An error the mod caught itself: rb.error(exc) inside except, or rb.error("message")."""
        try:
            severity = str(severity or "error").lower()
            if isinstance(error, BaseException):
                tb = error.__traceback__
                frames = frames_from_traceback(tb) if tb is not None else []
                message = "%s: %s" % (type(error).__name__, error)
            else:
                import sys
                frames = frames_from_stack(sys._getframe(1))
                message = str(error)
            return self.hub.report_error(message, frames, mod=self, severity=severity) > 0
        except Exception as e:
            self.hub.log("warning", "%s: %s" % (self.id, e))
            return False

    def guard(self, fn):
        """A decorator: errors in fn are reported to this mod, then raised again as usual."""
        import functools
        mod = self

        @functools.wraps(fn)
        def wrapper(*args, **kwargs):
            try:
                return fn(*args, **kwargs)
            except Exception as e:
                mod.error(e)
                raise
        return wrapper
