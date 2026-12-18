"""One game run against a real collector, using the built rainbow_analytics.ts4script:
    python3.7 -I tests/e2e/driver.py <server> <mod key> <path to rainbow_analytics.ts4script>
Runs in a Python made to look like the game's (tests/game_python.py), with the game's modules
faked (tests/fake_game.py), a Mods folder under a user-named path, and a script mod that
registers, counts something, and hits an error the game logs."""

import os
import shutil
import sys
import tempfile
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
import game_python  # noqa: E402,F401
import fake_game  # noqa: E402

server, key, built = sys.argv[1:4]
root = tempfile.mkdtemp(prefix="rainbow-e2e-")
user = os.path.join(root, "Users", "Jane Simmer", "Documents", "Electronic Arts", "The Sims 4")
mods = os.path.join(user, "Mods")
os.makedirs(os.path.join(mods, "MoodLighting"))
with open(os.path.join(user, "GameVersion.txt"), "wb") as f:
    f.write(b"\x00\x0e\x001.111.102.1030")
library = os.path.join(mods, "rainbow_analytics.ts4script")
shutil.copyfile(built, library)
mod_archive = os.path.join(mods, "MoodLighting", "mood_lighting.ts4script")
with zipfile.ZipFile(mod_archive, "w") as z:
    z.writestr("mood_lighting/__init__.py", '''
import rainbow_analytics, sims4.log
logger = sims4.log.Logger("MoodLighting")
rainbow = rainbow_analytics.register("mood_lighting", %r, name="Mood Lighting", version="0.3.0")

def recolor(sim):
    return sim["glow_color"]

def run():
    try:
        recolor({})
    except Exception as e:
        logger.exception("Recolor failed", exc=e)
''' % key)
with zipfile.ZipFile(os.path.join(mods, "other_mod.ts4script"), "w") as z:
    z.writestr("other_mod/__init__.py", "x = 1\n")

fake_game.install()
os.environ["RAINBOW_SERVER"] = server
os.environ["RAINBOW_NO_THREAD"] = "1"
sys.path[:0] = [library, mod_archive]
import mood_lighting  # noqa: E402
import rainbow_analytics  # noqa: E402
import zone  # noqa: E402

assert rainbow_analytics.__file__.startswith(library), rainbow_analytics.__file__
hub = rainbow_analytics.hub()
zone.Zone().on_loading_screen_animation_finished()
fake_game.DIALOGS[-1].press(True)  # "Got it"
mood_lighting.rainbow.event("config:hard_mode", 1)
mood_lighting.run()
hub.flush()
hub.shutdown()
print("E2E user_id=%s queued=%d http=%s" % (hub.state["install_id"], hub.queued_count(), "ok" if not hub.blocked else hub.blocked))
shutil.rmtree(root, ignore_errors=True)
