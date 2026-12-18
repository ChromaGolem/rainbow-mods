"""The game-independent core: the wire contract's vectors, scrubbing, consent rules, the queue on
disk, retries and attribution."""

import json
import unittest

import _paths  # noqa: F401
from rainbow_analytics import core

KEY = "rbm_" + "c" * 32


class FakeHost(object):
    sdk_version = "rainbow-sims4 0.1.0"
    loader = "ts4script"
    host_game = "the-sims-4"

    def __init__(self, mode="notice", files=None):
        self.mode = mode
        self.server = "http://collector.test"
        self.files = files if files is not None else {}
        self.sent = []
        self.reply = (200, "{}", {})
        self.clock = 1000.0
        self.logs = []

    def read(self, name):
        return self.files.get(name)

    def write(self, name, text):
        self.files[name] = text

    def log(self, level, text):
        self.logs.append((level, text))

    def now(self):
        return self.clock

    def device(self):
        return {"platform": "windows", "os_version": "windows 10.0.19045"}

    def mods(self):
        return [{"id": "mc_cmd_center", "version": "crc-1"}]

    def host_game_version(self):
        return "1.111.102.1030"

    def loader_version(self):
        return "3.7.0"

    def development(self):
        return False

    def context(self):
        return {}

    def post(self, url, body):
        self.sent.append((url, json.loads(body.decode("utf-8"))))
        return self.reply


def sent_events(host, category=None):
    return [e for _, batch in host.sent for e in batch if category is None or e["category"] == category]


class ContractTests(unittest.TestCase):
    def test_modpack_hash_vector(self):
        self.assertEqual(core.modpack_hash([{"id": "B", "version": "2"}, {"id": "a", "version": "1.0"}]), "a754b323def5d248")

    def test_scrub(self):
        text = core.scrub(r'File "C:\Users\Jane Doe\Documents\Electronic Arts\The Sims 4\Mods\x.py" jane@example.com /Users/jane/x 76561198000000000')
        self.assertNotIn("Jane", text)
        self.assertNotIn("jane", text)
        self.assertIn(r"C:\Users\<user>\Documents", text)
        self.assertIn("<email>", text)
        self.assertIn("<steamid>", text)
        self.assertIn("OneDrive - <org>", core.scrub(r"C:\Users\x\OneDrive - Contoso Ltd\Documents"))

    def test_fields_and_ids(self):
        self.assertEqual(core.clean_fields({"ok": 1, "bad name": 2, "s": "x" * 400, "l": [1, "a", {}]}),
                         {"ok": 1, "s": "x" * 256, "l": ["1", "a"]})
        self.assertEqual(core._event_id(" a : b "), "a:b")
        self.assertIsNone(core._event_id("a:b:c:d:e:f"))
        self.assertEqual(core.truncate("é" * 10, 5), "éé")


class VersionTests(unittest.TestCase):
    def test_versions_agree(self):
        import os
        import rainbow_analytics
        from rainbow_analytics import game
        self.assertEqual(rainbow_analytics.__version__, game.VERSION)
        with open(os.path.join(os.path.dirname(_paths.SRC), "CHANGELOG.md")) as f:
            self.assertIn("## %s " % game.VERSION, f.read())


class HubTests(unittest.TestCase):
    def make(self, mode="notice", files=None):
        host = FakeHost(mode, files)
        hub = core.Hub(host)
        rb = hub.register("my_mod", KEY, name="My Mod", version="1.0", packages={"my_mod"})
        hub.start(background=False)
        return host, hub, rb

    def test_session_start_event_shape(self):
        host, hub, rb = self.make()
        hub.flush()
        e = sent_events(host, "user")[0]
        self.assertEqual(host.sent[0][0], "http://collector.test/v2/%s/events" % KEY)
        for k in ("event_uuid", "user_id", "session_id", "client_ts"):
            self.assertTrue(e[k])
        self.assertEqual(e["mods"], [{"id": "mc_cmd_center", "version": "crc-1"}, {"id": "my_mod", "version": "1.0"}])
        self.assertEqual(e["modpack_hash"], core.modpack_hash(e["mods"]))
        self.assertEqual((e["host_game"], e["mod_id"], e["build"]), ("the-sims-4", "my_mod", "1.0"))

    def test_bad_key_sends_nothing(self):
        host = FakeHost()
        hub = core.Hub(host)
        rb = hub.register("x", "not-a-key")
        hub.start(background=False)
        self.assertFalse(rb.event("a:b"))
        hub.flush()
        self.assertEqual(host.sent, [])
        self.assertTrue(any("isn't a mod key" in t for _, t in host.logs))

    def test_attribution_by_package_and_archive(self):
        host, hub, rb = self.make()
        game = core.Frame("interactions.base", "T:/InGame/x.py", 10, "run")
        mine = core.Frame("my_mod.hooks", "my_mod/hooks.py", 5, "on_run")
        other = core.Frame("other_mod.x", "other/x.py", 1, "f")
        self.assertEqual(hub.report_error("KeyError: 'x'", [game, mine]), 1)
        self.assertEqual(hub.report_error("KeyError: 'y'", [game, other]), 0)
        self.assertEqual(hub.report_error("text only", [], traceback_text='File "C:/x/my_mod/hooks.py", line 5, in on_run'), 1)
        hub.flush()
        errors = sent_events(host, "error")
        self.assertEqual(len(errors), 2)
        self.assertIn("my_mod/hooks.py", errors[0]["message"])

    def test_notice_mode_defaults_on_and_off_switch_clears_queue(self):
        host, hub, rb = self.make()
        self.assertTrue(hub.needs_notice())
        self.assertTrue(rb.event("a:b"))
        hub.set_consent(crashes=False)
        self.assertEqual(hub.queued_count(), 0)
        self.assertFalse(rb.event("a:b"))
        self.assertFalse(rb.active)

    def test_ask_mode_sends_nothing_until_yes_and_usage_stays_off(self):
        host, hub, rb = self.make("ask")
        self.assertFalse(rb.event("a:b"))
        hub.report_error("Boom", [core.Frame("my_mod", "my_mod/__init__.py", 1, "f")])
        hub.flush()
        self.assertEqual(host.sent, [])
        self.assertEqual(len(hub.held_reports()), 1)
        hub.set_consent(crashes=True)
        hub.flush()
        self.assertEqual([e["category"] for e in sent_events(host)].count("error"), 1)
        self.assertFalse(rb.event("a:b"))
        hub.set_consent(usage=True)
        self.assertTrue(rb.event("a:b"))

    def test_queue_survives_a_restart_and_unfinished_session_is_closed(self):
        host, hub, rb = self.make()
        host.reply = (0, "", {})
        rb.event("a:b")
        hub.flush()
        hub.save_queue()
        files = host.files
        host2, hub2, rb2 = self.make(files=files)
        hub2.flush()
        cats = [e["category"] for e in sent_events(host2)]
        self.assertIn("design", cats)
        self.assertIn("session_end", cats)  # the first run never ended its session
        self.assertEqual(json.loads(files["state.json"])["session_num"], 2)

    def test_offline_backoff_and_refused_batches(self):
        host, hub, rb = self.make()
        host.reply = (503, "", {})
        hub.flush()
        self.assertEqual(len(host.sent), 1)
        hub.flush()
        self.assertEqual(len(host.sent), 1)  # waiting
        host.clock += 1000
        host.reply = (401, "", {})
        hub.flush()
        self.assertEqual(hub.queued_count(), 0)  # a retry can't fix a bad key
        self.assertTrue(any("refused mod key" in t for _, t in host.logs))

    def test_rate_limit_body(self):
        host, hub, rb = self.make()
        host.reply = (200, '{"rate_limited": true, "retry_after": 30, "dropped": 1}', {"Retry-After": "30"})
        hub.flush()
        rb.event("a:b")
        hub.flush()
        self.assertEqual(len(host.sent), 1)
        host.clock += 31
        hub.flush()
        self.assertEqual(len(host.sent), 2)

    def test_guard_reports_and_reraises(self):
        host, hub, rb = self.make()

        @rb.guard
        def explode():
            raise ValueError("nope")
        with self.assertRaises(ValueError):
            explode()
        self.assertTrue(rb.error("plain message"))
        hub.flush()
        messages = [e["message"] for e in sent_events(host, "error")]
        self.assertIn("ValueError: nope", messages[0])
        self.assertIn("plain message", messages[1])

    def test_errors_per_session_are_capped(self):
        host, hub, rb = self.make()
        for i in range(40):
            rb.error("error %d" % i)
        self.assertEqual(rb._error_count, core.MAX_ERRORS_PER_MOD_PER_SESSION)


if __name__ == "__main__":
    unittest.main()
