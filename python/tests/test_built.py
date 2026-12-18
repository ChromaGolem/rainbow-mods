"""The built .ts4script: Python 3.7 bytecode only, loads by zipimport in a Python without ssl or
hashlib, and its TLS client works from inside the archive. Needs a Python 3.7 (PYTHON37, or this
interpreter when it is 3.7) and openssl; skipped otherwise."""

import os
import shutil
import subprocess
import sys
import tempfile
import unittest
import zipfile

import _paths
import test_tls

PYTHON37 = os.environ.get("PYTHON37") or (sys.executable if sys.version_info[:2] == (3, 7) else shutil.which("python3.7"))
ROOT = os.path.dirname(_paths.HERE)


@unittest.skipUnless(PYTHON37 and shutil.which("openssl"), "needs Python 3.7 and openssl")
class BuiltArchive(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.out = tempfile.mkdtemp(prefix="rainbow-build-")
        subprocess.check_call([sys.executable, os.path.join(ROOT, "tools", "build.py"), "--python", PYTHON37, "--out", cls.out],
                              stdout=subprocess.DEVNULL)
        cls.archive = os.path.join(cls.out, "rainbow_analytics.ts4script")

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.out, ignore_errors=True)

    def test_only_bytecode_and_certificates(self):
        with zipfile.ZipFile(self.archive) as z:
            names = z.namelist()
            self.assertIn("rainbow_analytics/__init__.pyc", names)
            self.assertFalse([n for n in names if n.endswith(".py")])
            for n in names:
                if n.endswith(".pyc"):
                    self.assertEqual(z.read(n)[:4], b"\x42\x0d\x0d\x0a", n)
        with zipfile.ZipFile(os.path.join(self.out, "RainbowAnalytics_0.1.0_Nexus.zip")) as z:
            inner = z.read("RainbowAnalytics/rainbow_analytics.ts4script")
        nexus = os.path.join(self.out, "nexus.ts4script")
        with open(nexus, "wb") as f:
            f.write(inner)
        with zipfile.ZipFile(nexus) as z:
            self.assertEqual(z.read("rainbow_analytics/distribution.txt"), b"mode = ask\n")

    def test_tls_from_the_archive_in_a_game_like_python(self):
        work = tempfile.mkdtemp(prefix="rainbow-built-tls-")
        try:
            test_tls.make_chain(work)
            server = test_tls.Server(work)
            try:
                out = subprocess.check_output([PYTHON37, "-I", os.path.join(_paths.HERE, "built_check.py"), self.archive,
                                               str(server.port), os.path.join(work, "root.pem")], stderr=subprocess.STDOUT)
            finally:
                server.stop()
            self.assertIn(b"BUILT OK", out)
        finally:
            shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    unittest.main()
