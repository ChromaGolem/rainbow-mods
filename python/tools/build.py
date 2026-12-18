#!/usr/bin/env python3
"""Builds what players install:

    python3 python/tools/build.py --python /path/to/python3.7

  dist/rainbow_analytics.ts4script              the library (Python 3.7 bytecode + root certificates)
  dist/RainbowAnalytics_<ver>_CurseForge.zip   RainbowAnalytics/rainbow_analytics.ts4script + README
  dist/RainbowAnalytics_<ver>_Nexus.zip        the same, set to ask before sending (Nexus rules)

The Sims 4 loads only .pyc files compiled by Python 3.7 from a .ts4script, and silently skips
anything else, so the build needs a Python 3.7 interpreter and checks the bytecode of every file
it packs. Files inside the archive have fixed dates, so the same source gives the same bytes.
"""

import argparse
import io
import os
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
SRC = os.path.join(ROOT, "src", "rainbow_analytics")
PY37_MAGIC = b"\x42\x0d\x0d\x0a"
DATE = (2026, 1, 1, 0, 0, 0)

# Classic timestamp .pyc (what the game's zipimport expects); the sources are copied with a fixed
# modification time first so the header is the same on every build.
COMPILE = """
import py_compile, sys
for src, dst, shown in zip(*[iter(sys.argv[1:])] * 3):
    py_compile.compile(src, cfile=dst, dfile=shown, doraise=True)
"""
FIXED_MTIME = 1767225600  # 2026-01-01

README = """Rainbow Analytics for The Sims 4 ({version})
=========================================

A library mod: other mods use it to send their authors reports of the errors they cause, so the
authors can fix them. On its own it does nothing.

Install: put the RainbowAnalytics folder in Documents/Electronic Arts/The Sims 4/Mods, and turn on
Game Options > Other > Enable Custom Content and Mods and Script Mods Allowed.

{mode_text}

What is sent, only for mods that use it: the error and its traceback, the game version, your
installed packs, the names of your other script mods, your operating system, and a random id made
for this install. Never: your EA account, your name, your Sims or saves, your custom content.

Turn it off: type rainbow.off in the cheat console (Ctrl+Shift+C), or set crash_reports = off in
Documents/Electronic Arts/The Sims 4/mod_data/rainbow_analytics/settings.cfg.
rainbow.status shows what it is doing.

Source code (MIT): https://github.com/ChromaGolem/rainbow-mods/tree/main/python
"""

MODE_TEXT = {
    "notice": "The first time a lot loads, it shows a notice naming the mods that use it, with a button to turn it off.",
    "ask": "Nothing is sent until you agree: the first time a lot loads, it asks you.",
}


def version():
    with open(os.path.join(SRC, "__init__.py")) as f:
        return re.search(r'__version__ = "([^"]+)"', f.read()).group(1)


def compile_all(python):
    sources = sorted(n for n in os.listdir(SRC) if n.endswith(".py"))
    out = {}
    with tempfile.TemporaryDirectory() as tmp:
        args = []
        for name in sources:
            copy = os.path.join(tmp, name)
            shutil.copyfile(os.path.join(SRC, name), copy)
            os.utime(copy, (FIXED_MTIME, FIXED_MTIME))
            args += [copy, os.path.join(tmp, name + "c"), "rainbow_analytics/" + name]
        env = dict(os.environ)
        env.pop("SOURCE_DATE_EPOCH", None)  # it would switch py_compile to hash-based .pyc
        subprocess.check_call([python, "-I", "-c", COMPILE] + args, env=env)
        for name in sources:
            with open(os.path.join(tmp, name + "c"), "rb") as f:
                data = f.read()
            if data[:4] != PY37_MAGIC:
                sys.exit("%s was compiled by the wrong Python (magic %r); The Sims 4 needs 3.7" % (name, data[:4]))
            out["rainbow_analytics/" + name + "c"] = data
    return out


def _add(z, name, data):
    info = zipfile.ZipInfo(name, DATE)
    info.compress_type = zipfile.ZIP_DEFLATED
    info.external_attr = 0o644 << 16
    z.writestr(info, data)


def ts4script(compiled, mode):
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w") as z:
        for name in sorted(compiled):
            _add(z, name, compiled[name])
        with open(os.path.join(SRC, "cacert.pem"), "rb") as f:
            _add(z, "rainbow_analytics/cacert.pem", f.read())
        if mode == "ask":
            _add(z, "rainbow_analytics/distribution.txt", b"mode = ask\n")
    return buf.getvalue()


def player_zip(script, mode, ver):
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w") as z:
        _add(z, "RainbowAnalytics/rainbow_analytics.ts4script", script)
        _add(z, "RainbowAnalytics/README.txt", README.format(version=ver, mode_text=MODE_TEXT[mode]).encode("utf-8"))
        with open(os.path.join(ROOT, "LICENSE.md"), "rb") as f:
            _add(z, "RainbowAnalytics/LICENSE.txt", f.read())
    return buf.getvalue()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--python", default=os.environ.get("PYTHON37", "python3.7"), help="a Python 3.7 interpreter")
    parser.add_argument("--out", default=os.path.join(ROOT, "dist"))
    args = parser.parse_args()
    ver = version()
    compiled = compile_all(args.python)
    os.makedirs(args.out, exist_ok=True)
    notice = ts4script(compiled, "notice")
    outputs = {
        "rainbow_analytics.ts4script": notice,
        "RainbowAnalytics_%s_CurseForge.zip" % ver: player_zip(notice, "notice", ver),
        "RainbowAnalytics_%s_Nexus.zip" % ver: player_zip(ts4script(compiled, "ask"), "ask", ver),
    }
    for name, data in outputs.items():
        with open(os.path.join(args.out, name), "wb") as f:
            f.write(data)
        print("%-45s %7d bytes" % (name, len(data)))


if __name__ == "__main__":
    main()
