"""Makes this Python look like The Sims 4's: no ssl, _ssl, _hashlib (and so no OpenSSL hashes),
as reported from the game (`No module named '_ssl'`). Import it first; hashlib is blocked too, so
the library's pure-Python SHA-2 is what runs."""

import sys

BLOCKED = {"ssl", "_ssl", "_hashlib", "hashlib"}

for name in list(sys.modules):
    if name in BLOCKED:
        del sys.modules[name]


class _Block(object):
    def find_spec(self, name, path=None, target=None):
        if name in BLOCKED:
            raise ImportError("No module named '%s' (as in The Sims 4)" % name)
        return None

    find_module = None


sys.meta_path.insert(0, _Block())
