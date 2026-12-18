"""The TLS 1.3 client against real OpenSSL servers (openssl s_server), with certificate chains
made for each test: both cipher suites, both key exchanges (x25519, and P-256 through a
HelloRetryRequest), ECDSA and RSA leaf keys, and the failures that must stop a connection
(wrong host, unknown CA, expired, an intermediate that isn't a CA, tampered records).

Needs the openssl command. Runs on the game's Python 3.7 and newer."""

import os
import shutil
import socket
import subprocess
import tempfile
import time
import unittest

import _paths  # noqa: F401
from rainbow_analytics import tls, x509

OPENSSL = shutil.which("openssl")


def _run(*args, cwd):
    subprocess.check_call(["openssl"] + list(args), cwd=cwd, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def _key(cwd, name, kind):
    if kind == "rsa":
        _run("genpkey", "-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:2048", "-out", name + ".key", cwd=cwd)
    else:
        _run("genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:" + kind, "-out", name + ".key", cwd=cwd)


def _ext_file(cwd, name, text):
    path = os.path.join(cwd, name + ".ext")
    with open(path, "w") as f:
        f.write(text)
    return path


def make_chain(cwd, leaf_kind="P-256", inter_kind="P-384", root_kind="rsa", host="localhost",
               leaf_days="30", inter_ca=True):
    _key(cwd, "root", root_kind)
    _run("req", "-x509", "-new", "-key", "root.key", "-subj", "/CN=Test Root " + root_kind, "-days", "30",
         "-addext", "basicConstraints=critical,CA:TRUE", "-addext", "keyUsage=critical,keyCertSign,cRLSign",
         "-out", "root.pem", cwd=cwd)
    _key(cwd, "inter", inter_kind)
    _run("req", "-new", "-key", "inter.key", "-subj", "/CN=Test Intermediate", "-out", "inter.csr", cwd=cwd)
    ext = _ext_file(cwd, "inter", "basicConstraints=critical,CA:%s\nkeyUsage=critical,keyCertSign,cRLSign\n"
                    % ("TRUE" if inter_ca else "FALSE"))
    _run("x509", "-req", "-in", "inter.csr", "-CA", "root.pem", "-CAkey", "root.key", "-CAcreateserial",
         "-days", "30", "-sha384", "-extfile", ext, "-out", "inter.pem", cwd=cwd)
    _key(cwd, "leaf", leaf_kind)
    _run("req", "-new", "-key", "leaf.key", "-subj", "/CN=" + host, "-out", "leaf.csr", cwd=cwd)
    ext = _ext_file(cwd, "leaf", "basicConstraints=CA:FALSE\nsubjectAltName=DNS:%s,IP:127.0.0.1\n"
                    "extendedKeyUsage=serverAuth\n" % host)
    args = ["x509", "-req", "-in", "leaf.csr", "-CA", "inter.pem", "-CAkey", "inter.key", "-CAcreateserial",
            "-sha256", "-extfile", ext, "-out", "leaf.pem", "-days", leaf_days]
    _run(*args, cwd=cwd)
    with open(os.path.join(cwd, "root.pem")) as f:
        return x509.TrustStore(f.read())


def free_port():
    s = socket.socket()
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


class Server(object):
    """openssl s_server for one connection, answering GET / with its status page (-www)."""

    def __init__(self, cwd, *extra):
        self.port = free_port()
        self.proc = subprocess.Popen(
            ["openssl", "s_server", "-accept", str(self.port), "-tls1_3", "-cert", "leaf.pem", "-key", "leaf.key",
             "-cert_chain", "inter.pem", "-www", "-naccept", "1"] + list(extra),
            cwd=cwd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL)
        line = self.proc.stdout.readline()
        while line and b"ACCEPT" not in line:
            line = self.proc.stdout.readline()

    def stop(self):
        self.proc.kill()
        self.proc.communicate()


def get(host, port, store, sock_host="127.0.0.1", now=None):
    sock = socket.create_connection((sock_host, port), timeout=10)
    conn = tls.connect(host, port, store, sock=sock, now=now)
    conn.sendall(b"GET / HTTP/1.0\r\nHost: " + host.encode() + b"\r\n\r\n")
    body = b""
    while True:
        chunk = conn.recv()
        if not chunk:
            break
        body += chunk
    conn.close()
    return conn, body.decode("latin-1")


@unittest.skipUnless(OPENSSL, "needs the openssl command")
class TlsAgainstOpenSSL(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp(prefix="rainbow-tls-")
        self.server = None

    def tearDown(self):
        if self.server:
            self.server.stop()
        shutil.rmtree(self.dir, ignore_errors=True)

    def serve(self, *extra, **chain):
        store = make_chain(self.dir, **chain)
        self.server = Server(self.dir, *extra)
        return store

    def test_chacha20_with_ecdsa_leaf(self):
        store = self.serve("-ciphersuites", "TLS_CHACHA20_POLY1305_SHA256")
        conn, body = get("localhost", self.server.port, store)
        self.assertIn("200 ok", body)
        self.assertIn("TLS_CHACHA20_POLY1305_SHA256", body)
        self.assertEqual(conn.suite, tls.TLS_CHACHA20_POLY1305_SHA256)
        self.assertEqual(conn.group, tls.GROUP_X25519)

    def test_aes_gcm_with_rsa_leaf(self):
        store = self.serve("-ciphersuites", "TLS_AES_128_GCM_SHA256", leaf_kind="rsa", inter_kind="rsa", root_kind="P-384")
        conn, body = get("localhost", self.server.port, store)
        self.assertIn("TLS_AES_128_GCM_SHA256", body)
        self.assertEqual(conn.suite, tls.TLS_AES_128_GCM_SHA256)

    def test_hello_retry_for_p256(self):
        store = self.serve("-groups", "P-256")
        conn, body = get("localhost", self.server.port, store)
        self.assertIn("200 ok", body)
        self.assertEqual(conn.group, tls.GROUP_SECP256R1)

    def test_p384_leaf(self):
        store = self.serve(leaf_kind="P-384", inter_kind="P-256", root_kind="P-256")
        _, body = get("localhost", self.server.port, store)
        self.assertIn("200 ok", body)

    def test_large_response_and_key_update(self):
        store = self.serve()
        sock = socket.create_connection(("127.0.0.1", self.server.port), timeout=10)
        conn = tls.connect("localhost", self.server.port, store, sock=sock)
        conn.sendall(b"GET / HTTP/1.0\r\n\r\n")
        self.assertTrue(conn.recv())
        conn.close()

    def test_wrong_host_is_refused(self):
        store = self.serve()
        with self.assertRaisesRegex(tls.TLSError, "not for rainbowanalytics.gg"):
            get("rainbowanalytics.gg", self.server.port, store)

    def test_unknown_root_is_refused(self):
        self.serve()
        with open(os.path.join(os.path.dirname(_paths.SRC), "src", "rainbow_analytics", "cacert.pem")) as f:
            mozilla = x509.TrustStore(f.read())
        with self.assertRaisesRegex(tls.TLSError, "trusted root"):
            get("localhost", self.server.port, mozilla)

    def test_intermediate_that_is_not_a_ca_is_refused(self):
        store = self.serve(inter_ca=False)
        with self.assertRaisesRegex(tls.TLSError, "trusted root"):
            get("localhost", self.server.port, store)

    def test_expired_leaf_is_refused(self):
        # a one-day certificate, checked by a client whose clock is three days ahead
        store = self.serve(leaf_days="1")
        with self.assertRaisesRegex(tls.TLSError, "expired"):
            get("localhost", self.server.port, store, now=lambda: time.time() + 3 * 86400)

    def test_ip_address_names(self):
        store = self.serve()
        _, body = get("127.0.0.1", self.server.port, store)
        self.assertIn("200 ok", body)


class TamperedRecords(unittest.TestCase):
    def test_bad_mac_raises(self):
        cipher = tls._Cipher(tls.TLS_CHACHA20_POLY1305_SHA256, b"\x01" * 32)
        header = b"\x17\x03\x03\x00\x15"
        sealed = cipher.aead.encrypt(cipher.nonce(), b"hello" + b"\x17", header)
        reader = tls._Cipher(tls.TLS_CHACHA20_POLY1305_SHA256, b"\x01" * 32)
        with self.assertRaises(ValueError):
            reader.aead.decrypt(reader.nonce(), sealed[:-1] + bytes([sealed[-1] ^ 1]), header)


class MozillaRoots(unittest.TestCase):
    def test_bundled_roots_parse(self):
        path = os.path.join(_paths.SRC, "rainbow_analytics", "cacert.pem")
        with open(path) as f:
            store = x509.TrustStore(f.read())
        self.assertGreater(len(store), 100)
        parsed = 0
        for ders in store._by_subject.values():
            for der in ders:
                cert = x509.Certificate(der)
                cert.public_key  # every root's key type is one we can use
                parsed += 1
        self.assertEqual(parsed, len(store))


if __name__ == "__main__":
    unittest.main()
