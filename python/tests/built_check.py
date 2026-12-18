"""Run by test_built.py in a game-like Python 3.7 (tests/game_python.py): imports the library from
the built .ts4script alone (bytecode, no sources) and makes a TLS connection with it to an
openssl s_server, using the archive's own code for every step."""

import os
import socket
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import game_python  # noqa: E402,F401

archive, port, root_pem = sys.argv[1], int(sys.argv[2]), sys.argv[3]
sys.path.insert(0, archive)
from rainbow_analytics import tls, transport, x509, crypto  # noqa: E402

assert tls.__file__.startswith(archive), tls.__file__
assert crypto.sha256 is crypto._sha256_pure, "hashlib should be unavailable here"
assert len(transport.trust_store()) > 100, "Mozilla roots didn't load from the archive"
with open(root_pem) as f:
    store = x509.TrustStore(f.read())
sock = socket.create_connection(("127.0.0.1", port), timeout=20)
conn = tls.connect("localhost", port, store, sock=sock)
conn.sendall(b"GET / HTTP/1.0\r\n\r\n")
data = b""
while True:
    chunk = conn.recv()
    if not chunk:
        break
    data += chunk
print("BUILT OK" if b"200 ok" in data else "BUILT BAD %r" % data[:200])
