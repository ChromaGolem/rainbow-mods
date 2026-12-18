"""The library as the game would run it: two script mods packed as .ts4script files in a fake
Mods folder, imported through zipimport like the game does, registering with Rainbow, and errors
reaching the game's sims4.log.exception. Sends over real HTTP to a capturing server."""

import importlib
import json
import os
import shutil
import sys
import tempfile
import threading
import unittest
import zipfile
from http.server import BaseHTTPRequestHandler, HTTPServer

import _paths  # noqa: F401
import fake_game

KEY_A = "rbm_" + "a" * 32
KEY_B = "rbm_" + "b" * 32

MOD_A = '''
import rainbow_analytics
import sims4.log
logger = sims4.log.Logger("AlphaMod", default_owner="alpha")
rainbow = rainbow_analytics.register("alpha_mod", "%s", name="Alpha Mod", version="2.0")

def broken_interaction():
    return {}["missing_key"]

def run_interaction():
    try:
        broken_interaction()
    except Exception as e:
        logger.exception("Interaction failed", exc=e)
''' % KEY_A

MOD_B = '''
import rainbow_analytics
rainbow = rainbow_analytics.register("beta_mod", "%s", name="Beta Mod", version="1.1")

def call_back(fn):
    return fn()
''' % KEY_B


class Capture(BaseHTTPRequestHandler):
    received = []
    status = 200
    reply = b'{"ok":true}'

    def do_POST(self):
        body = self.rfile.read(int(self.headers["Content-Length"]))
        Capture.received.append((self.path, json.loads(body.decode("utf-8"))))
        self.send_response(Capture.status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(Capture.reply)))
        self.end_headers()
        self.wfile.write(Capture.reply)

    def log_message(self, *args):
        pass


def events(key=None, category=None):
    out = []
    for path, batch in Capture.received:
        if key and ("/v2/%s/" % key) not in path:
            continue
        out.extend(e for e in batch if category is None or e["category"] == category)
    return out


class GameTest(unittest.TestCase):
    def setUp(self):
        fake_game.install()
        for name in list(sys.modules):
            if name.split(".")[0] in ("rainbow_analytics", "alpha", "beta"):
                del sys.modules[name]
        self.root = tempfile.mkdtemp(prefix="rainbow-sims-")
        self.user = os.path.join(self.root, "The Sims 4")
        self.mods = os.path.join(self.user, "Mods")
        os.makedirs(os.path.join(self.mods, "Alpha"))
        with open(os.path.join(self.user, "GameVersion.txt"), "wb") as f:
            f.write(b"\x00\x0b\x001.111.102.1030")
        self._zip(os.path.join(self.mods, "Alpha", "alpha.ts4script"), {"alpha/__init__.py": MOD_A})
        self._zip(os.path.join(self.mods, "beta.ts4script"), {"beta/__init__.py": MOD_B})
        self._zip(os.path.join(self.mods, "mc_cmd_center.ts4script"), {"mc/__init__.py": "x = 1\n"})
        self._zip(os.path.join(self.mods, "rainbow_analytics.ts4script"), {})
        Capture.received = []
        Capture.status = 200
        Capture.reply = b'{"ok":true}'
        self.server = HTTPServer(("127.0.0.1", 0), Capture)
        threading.Thread(target=self.server.serve_forever, daemon=True).start()
        os.environ["RAINBOW_NO_THREAD"] = "1"
        self.added_paths = []

    def tearDown(self):
        self.server.shutdown()
        for p in self.added_paths:
            sys.path.remove(p)
        shutil.rmtree(self.root, ignore_errors=True)
        os.environ.pop("RAINBOW_NO_THREAD", None)

    def _zip(self, path, files):
        with zipfile.ZipFile(path, "w") as z:
            for name, text in files.items():
                z.writestr(name, text)

    def start(self, mode=None, settings=None):
        import rainbow_analytics
        from rainbow_analytics import game
        game._installed.clear()
        game._first_zone.clear()
        if settings:
            os.makedirs(os.path.join(self.user, "mod_data", "rainbow_analytics"), exist_ok=True)
            with open(os.path.join(self.user, "mod_data", "rainbow_analytics", "settings.cfg"), "w") as f:
                f.write(settings)
        host = game.Sims4Host(user_folder=self.user, server="http://127.0.0.1:%d" % self.server.server_port,
                              distribution=mode)
        self.hub = rainbow_analytics.hub(host)
        for archive in (os.path.join(self.mods, "Alpha", "alpha.ts4script"), os.path.join(self.mods, "beta.ts4script")):
            sys.path.insert(0, archive)
            self.added_paths.append(archive)
        self.alpha = importlib.import_module("alpha")
        self.beta = importlib.import_module("beta")
        return self.hub

    def zone_load(self):
        import zone
        zone.Zone().on_loading_screen_animation_finished()

    def test_sessions_carry_the_mod_list_game_version_and_packs(self):
        hub = self.start()
        hub.flush()
        starts = events(category="user")
        self.assertEqual(sorted(e["mod_id"] for e in starts), ["alpha_mod", "beta_mod"])
        e = events(KEY_A, "user")[0]
        self.assertEqual(e["host_game"], "the-sims-4")
        self.assertEqual(e["host_game_version"], "1.111.102.1030")
        self.assertEqual(e["loader"], "ts4script")
        self.assertEqual(e["sdk_version"], "rainbow-sims4 0.1.0")
        self.assertEqual(e["build"], "2.0")
        # beta registered second, so its session start has the whole list
        e = events(KEY_B, "user")[0]
        ids = sorted(m["id"] for m in e["mods"])
        self.assertEqual(ids, ["alpha_mod", "beta_mod", "mc_cmd_center", "rainbow_analytics"])
        self.assertIn({"id": "rainbow_analytics", "version": "0.1.0"}, e["mods"])
        self.assertTrue(all(m["version"].startswith("crc-") for m in e["mods"] if m["id"] == "mc_cmd_center"))
        self.assertEqual(len(e["modpack_hash"]), 16)

    def test_a_logged_exception_goes_only_to_the_mod_in_the_traceback(self):
        hub = self.start()
        self.alpha.run_interaction()
        self.assertEqual(fake_game.LOGGED[-1], ("AlphaMod", "Interaction failed"))  # the game still logs it
        hub.flush()
        errors = events(category="error")
        self.assertEqual([e["mod_id"] for e in errors], ["alpha_mod"])
        e = errors[0]
        self.assertIn("KeyError: 'missing_key'", e["message"])
        self.assertIn("broken_interaction", e["message"])
        self.assertIn("Traceback (most recent call last)", e["message"])
        self.assertEqual(e["custom_fields"]["packs"], ["EP01", "GP04"])
        self.assertEqual(e["custom_fields"]["logged_by"], "alpha")

    def test_game_errors_without_a_registered_mod_are_dropped(self):
        hub = self.start()
        import sims4.log
        try:
            {}["game bug"]
        except KeyError as e:
            sims4.log.exception("Interactions", "Game code failed", exc=e)
        hub.flush()
        self.assertEqual(events(category="error"), [])

    def test_a_mod_that_called_into_the_failing_code_is_blamed_too(self):
        hub = self.start()
        import sims4.log

        def game_callback():
            try:
                raise ValueError("bad tuning")
            except ValueError as e:
                sims4.log.exception("Callbacks", "callback failed", exc=e)
        self.beta.call_back(game_callback)
        hub.flush()
        self.assertEqual([e["mod_id"] for e in events(category="error")], ["beta_mod"])

    def test_repeats_are_sent_once_per_session(self):
        hub = self.start()
        for _ in range(5):
            self.alpha.run_interaction()
        hub.flush()
        self.assertEqual(len(events(category="error")), 1)

    def test_s4cl_logged_exceptions_are_caught_after_the_first_lot_load(self):
        hub = self.start()
        self.zone_load()
        from sims4communitylib.exceptions.common_exceptions_handler import CommonExceptionHandler
        try:
            self.alpha.broken_interaction()
        except KeyError as e:
            CommonExceptionHandler.log_exception("identity", "S4CL caught it", exception=e)
        hub.flush()
        msgs = [e["message"] for e in events(KEY_A, "error")]
        self.assertTrue(any("S4CL caught it" in m for m in msgs), msgs)
        self.assertEqual(CommonExceptionHandler.LOGGED[-1], "S4CL caught it")

    def test_notice_once_and_turn_off(self):
        hub = self.start()
        self.zone_load()
        self.assertEqual(len(fake_game.DIALOGS), 1)
        dialog = fake_game.DIALOGS[0]
        self.assertIn("Alpha Mod", dialog.text)
        self.assertIn("rainbow.off", dialog.text)
        self.assertEqual((dialog.ok, dialog.cancel), ("Got it", "Turn off"))
        self.zone_load()
        self.assertEqual(len(fake_game.DIALOGS), 1)  # once
        dialog.press(False)
        self.assertFalse(hub.consent()["crashes"])
        with open(os.path.join(self.user, "mod_data", "rainbow_analytics", "settings.cfg")) as f:
            self.assertIn("crash_reports = off", f.read())
        Capture.received = []
        self.alpha.run_interaction()
        hub.flush()
        self.assertEqual(events(), [])

    def test_settings_file_is_the_off_switch(self):
        hub = self.start(settings="crash_reports = off\n")
        self.alpha.run_interaction()
        hub.flush()
        self.assertEqual(events(), [])
        self.assertFalse(self.alpha.rainbow.active)

    def test_ask_mode_holds_reports_until_the_player_says_send(self):
        hub = self.start(mode="ask")
        self.alpha.run_interaction()
        hub.flush()
        self.assertEqual(events(), [])
        self.assertEqual(len(hub.held_reports()), 1)
        self.zone_load()
        dialog = fake_game.DIALOGS[-1]
        self.assertIn("1 error report from Alpha Mod is waiting", dialog.text)
        self.assertEqual((dialog.ok, dialog.cancel), ("Send", "Don't send"))
        dialog.press(True)
        hub.flush()
        self.assertEqual([e["mod_id"] for e in events(category="error")], ["alpha_mod"])
        self.assertEqual(events(category="design"), [])  # usage stays off until asked separately
        self.alpha.rainbow.event("config:autonomy_off", 1)
        hub.flush()
        self.assertEqual(events(category="design"), [])

    def test_usage_events(self):
        hub = self.start()
        self.alpha.rainbow.event("config:autonomy_off", 0)  # carries the list once (beta registered since)
        self.alpha.rainbow.event("config:autonomy_off", 1)
        self.alpha.rainbow.track("party_thrown", {"guests": 8})
        self.alpha.rainbow.progression("complete", "career", "astronaut", score=10)
        hub.flush()
        design = events(KEY_A, "design")[1]
        self.assertEqual((design["event_id"], design["value"]), ("config:autonomy_off", 1))
        self.assertNotIn("mods", design)  # list sent once with the session start
        self.assertEqual(events(KEY_A, "event")[0]["custom_fields"], {"guests": 8})
        self.assertEqual(events(KEY_A, "progression")[0]["event_id"], "Complete:career:astronaut")

    def test_cheat_commands(self):
        hub = self.start()
        fake_game.OUTPUT.clear()
        fake_game.COMMANDS["rainbow.status"]()
        self.assertIn("alpha_mod 2.0", "\n".join(fake_game.OUTPUT))
        fake_game.COMMANDS["rainbow.off"]()
        self.assertFalse(hub.consent()["crashes"])
        fake_game.COMMANDS["rainbow.on"]()
        self.assertTrue(hub.consent()["crashes"])
        fake_game.COMMANDS["rainbow.test"]("alpha_mod")
        self.assertIn("Turn on rainbow.dev", fake_game.OUTPUT[-1])
        fake_game.COMMANDS["rainbow.dev"]("on")
        fake_game.COMMANDS["rainbow.test"]("alpha_mod")
        hub.flush()
        test = [e for e in events(KEY_A, "error") if "Rainbow test error" in e["message"]]
        self.assertEqual(test[0]["environment"], "development")

    def test_privacy_protector_stops_sending_quietly(self):
        hub = self.start()

        class PrivacyViolationException(Exception):
            pass

        def refuse(url, body):
            raise PrivacyViolationException("Blocking privacy violation!")
        hub.host.post = refuse
        self.alpha.run_interaction()
        hub.flush()
        self.assertEqual(hub.blocked, "a privacy mod blocks network access")
        calls = []
        hub.host.post = lambda url, body: calls.append(url)
        hub.flush()
        self.assertEqual(calls, [])  # not tried again this session
        self.assertGreater(hub.queued_count(), 0)  # kept for a later session

    def test_rate_limit_pauses_the_queue(self):
        hub = self.start()
        Capture.reply = b'{"rate_limited":true,"retry_after":120,"dropped":0}'
        hub.flush()
        sent = len(Capture.received)
        self.alpha.rainbow.event("x:y")
        hub.flush()
        self.assertEqual(len(Capture.received), sent)

    def test_rainbow_errors_never_break_the_game(self):
        hub = self.start()
        hub.host.context = lambda: 1 / 0
        self.alpha.run_interaction()  # no exception escapes
        self.assertEqual(fake_game.LOGGED[-1][1], "Interaction failed")


if __name__ == "__main__":
    unittest.main()
