"""A small TLS 1.3 client (RFC 8446) for a Python without the ssl module.

The Sims 4's Python has sockets but no ssl, so this is how the library reaches
https://rainbowanalytics.gg. It does one thing: a TLS 1.3 client connection that checks the
server's certificate chain against Mozilla's roots and the host name. What it supports:

  - cipher suites TLS_CHACHA20_POLY1305_SHA256 (preferred: fastest in plain Python) and
    TLS_AES_128_GCM_SHA256 (the one every TLS 1.3 server must support)
  - key exchange x25519, and secp256r1 when the server asks for it with a HelloRetryRequest
  - server signatures ECDSA P-256/P-384, RSA-PSS and (in certificates) RSA PKCS#1 v1.5
  - ALPN http/1.1, server name indication, KeyUpdate, close_notify

What it leaves out on purpose: TLS 1.2 and older, session resumption and 0-RTT, client
certificates, compression. A server that needs any of these fails the handshake with a clear
error, and the library keeps reports queued.

Part of Rainbow Analytics for The Sims 4 (sdk/mods/sims4). MIT License, Chroma Golem Inc.
"""

import socket
import struct
import time

from . import crypto, x509

# Record content types
CHANGE_CIPHER_SPEC, ALERT, HANDSHAKE, APPLICATION_DATA = 20, 21, 22, 23
# Handshake types
CLIENT_HELLO, SERVER_HELLO, NEW_SESSION_TICKET, ENCRYPTED_EXTENSIONS = 1, 2, 4, 8
CERTIFICATE, CERTIFICATE_REQUEST, CERTIFICATE_VERIFY, FINISHED, KEY_UPDATE = 11, 13, 15, 20, 24
MESSAGE_HASH = 254

TLS_AES_128_GCM_SHA256 = 0x1301
TLS_CHACHA20_POLY1305_SHA256 = 0x1303
SUITES = {
    TLS_CHACHA20_POLY1305_SHA256: (crypto.ChaCha20Poly1305, 32, crypto.SHA256),
    TLS_AES_128_GCM_SHA256: (crypto.AESGCM, 16, crypto.SHA256),
}

GROUP_X25519, GROUP_SECP256R1 = 0x001d, 0x0017

# signature scheme -> (kind, hash, pss, curve the key must be on)
SCHEMES = {
    0x0403: ("ecdsa", crypto.SHA256, False, crypto.P256),
    0x0503: ("ecdsa", crypto.SHA384, False, crypto.P384),
    0x0804: ("rsa", crypto.SHA256, True, None),
    0x0805: ("rsa", crypto.SHA384, True, None),
    0x0806: ("rsa", crypto.SHA512, True, None),
    0x0401: ("rsa", crypto.SHA256, False, None),  # certificates only
    0x0501: ("rsa", crypto.SHA384, False, None),
    0x0601: ("rsa", crypto.SHA512, False, None),
}
HANDSHAKE_SCHEMES = (0x0403, 0x0503, 0x0804, 0x0805, 0x0806)

HRR_RANDOM = bytes.fromhex("cf21ad74e59a6111be1d8c021e65b891c2a211167abb8c5e079e09e2c8a8339c")

ALERTS = {0: "close_notify", 10: "unexpected_message", 20: "bad_record_mac", 40: "handshake_failure",
          42: "bad_certificate", 47: "illegal_parameter", 48: "unknown_ca", 50: "decode_error",
          51: "decrypt_error", 70: "protocol_version", 71: "insufficient_security", 80: "internal_error",
          109: "missing_extension", 110: "unsupported_extension", 112: "unrecognized_name",
          116: "certificate_required", 120: "no_application_protocol"}

MAX_RECORD = 16384


class TLSError(Exception):
    pass


def _u8(b):
    return bytes([len(b)]) + b


def _u16(b):
    return struct.pack(">H", len(b)) + b


def _u24(b):
    return struct.pack(">I", len(b))[1:] + b


def _ext(kind, body):
    return struct.pack(">H", kind) + _u16(body)


class _Reader(object):
    def __init__(self, data):
        self.data, self.pos = data, 0

    def take(self, n):
        if self.pos + n > len(self.data):
            raise TLSError("decode_error: message too short")
        out = self.data[self.pos:self.pos + n]
        self.pos += n
        return out

    def u8(self):
        return self.take(1)[0]

    def u16(self):
        return struct.unpack(">H", self.take(2))[0]

    def u24(self):
        return int.from_bytes(self.take(3), "big")

    def vec8(self):
        return self.take(self.u8())

    def vec16(self):
        return self.take(self.u16())

    def vec24(self):
        return self.take(self.u24())

    def done(self):
        return self.pos >= len(self.data)


class _Cipher(object):
    def __init__(self, suite, secret):
        aead_class, key_len, h = SUITES[suite]
        self.h = h
        self.secret = secret
        self.aead = aead_class(crypto.hkdf_expand_label(h, secret, b"key", b"", key_len))
        self.iv = crypto.hkdf_expand_label(h, secret, b"iv", b"", 12)
        self.seq = 0
        self.suite = suite

    def nonce(self):
        n = (self.seq).to_bytes(12, "big")
        self.seq += 1
        return bytes(a ^ b for a, b in zip(self.iv, n))

    def next_generation(self):
        return _Cipher(self.suite, crypto.hkdf_expand_label(self.h, self.secret, b"traffic upd", b"", self.h.size))


class TLSConnection(object):
    """TLSConnection(socket, "rainbowanalytics.gg", trust_store).handshake(), then send/recv."""

    def __init__(self, sock, host, store, now=None, alpn=(b"http/1.1",)):
        self.sock = sock
        self.host = host
        self.store = store
        self.now = now or time.time
        self.alpn = alpn
        self._buf = b""
        self._app = b""
        self._hs_buf = b""
        self._read = None
        self._write = None
        self._closed = False
        self.suite = None
        self.group = None
        self.alpn_selected = None
        self.certificate = None

    # ── records ──

    def _recv_exact(self, n):
        while len(self._buf) < n:
            chunk = self.sock.recv(max(4096, n - len(self._buf)))
            if not chunk:
                raise TLSError("connection closed by the server")
            self._buf += chunk
        out, self._buf = self._buf[:n], self._buf[n:]
        return out

    def _read_record(self):
        """(content type, plaintext) of the next record, decrypting once keys are set."""
        while True:
            header = self._recv_exact(5)
            ctype, version, length = header[0], header[1:3], struct.unpack(">H", header[3:5])[0]
            if length > MAX_RECORD + 256:
                raise TLSError("record_overflow")
            body = self._recv_exact(length)
            if ctype == CHANGE_CIPHER_SPEC:
                continue  # middlebox compatibility; ignored in TLS 1.3
            if self._read is None or ctype != APPLICATION_DATA:
                if ctype == ALERT:
                    self._alert(body)
                if self._read is not None:
                    raise TLSError("unexpected_message: plaintext record after keys were set")
                return ctype, body
            plain = self._read.aead.decrypt(self._read.nonce(), body, header)
            i = len(plain) - 1
            while i >= 0 and plain[i] == 0:
                i -= 1
            if i < 0:
                raise TLSError("unexpected_message: empty inner record")
            ctype, plain = plain[i], plain[:i]
            if ctype == ALERT:
                self._alert(plain)
            return ctype, plain

    def _alert(self, body):
        level, desc = (body[0], body[1]) if len(body) >= 2 else (2, 80)
        if desc == 0:
            self._closed = True
            raise EOFError("close_notify")
        raise TLSError("server sent alert %s" % ALERTS.get(desc, desc))

    def _write_record(self, ctype, data):
        for off in range(0, max(1, len(data)), MAX_RECORD):
            chunk = data[off:off + MAX_RECORD]
            if self._write is None:
                self.sock.sendall(bytes([ctype]) + b"\x03\x03" + _u16(chunk))
                continue
            inner = chunk + bytes([ctype])
            length = len(inner) + self._write.aead.tag_size
            header = bytes([APPLICATION_DATA]) + b"\x03\x03" + struct.pack(">H", length)
            self.sock.sendall(header + self._write.aead.encrypt(self._write.nonce(), inner, header))

    def _next_handshake(self):
        """(type, body, raw message) of the next handshake message (they can span records)."""
        while True:
            if len(self._hs_buf) >= 4:
                length = int.from_bytes(self._hs_buf[1:4], "big")
                if len(self._hs_buf) >= 4 + length:
                    raw = self._hs_buf[:4 + length]
                    self._hs_buf = self._hs_buf[4 + length:]
                    return raw[0], raw[4:], raw
            ctype, data = self._read_record()
            if ctype != HANDSHAKE:
                raise TLSError("unexpected_message: expected a handshake message, got record type %d" % ctype)
            self._hs_buf += data

    # ── handshake ──

    def _client_hello(self, shares, cookie=None):
        random = self._client_random  # the same in a retried ClientHello
        ext = _ext(0, _u16(b"\x00" + _u16(self.host.encode("ascii"))))  # server_name
        ext += _ext(10, _u16(struct.pack(">HH", GROUP_X25519, GROUP_SECP256R1)))  # supported_groups
        ext += _ext(13, _u16(b"".join(struct.pack(">H", s) for s in SCHEMES)))  # signature_algorithms
        ext += _ext(43, _u8(b"\x03\x04"))  # supported_versions: TLS 1.3
        ext += _ext(51, _u16(b"".join(struct.pack(">H", g) + _u16(pub) for g, pub in shares)))  # key_share
        if self.alpn:
            ext += _ext(16, _u16(b"".join(_u8(p) for p in self.alpn)))
        if cookie is not None:
            ext += _ext(44, _u16(cookie))
        body = b"\x03\x03" + random + _u8(self._session_id)
        body += _u16(struct.pack(">HH", TLS_CHACHA20_POLY1305_SHA256, TLS_AES_128_GCM_SHA256))
        body += b"\x01\x00" + _u16(ext)
        return bytes([CLIENT_HELLO]) + _u24(body)

    def _new_share(self, group):
        if group == GROUP_X25519:
            private, public = crypto.x25519_keypair()
        elif group == GROUP_SECP256R1:
            private, public = crypto.P256.keypair()
        else:
            raise TLSError("server asked for an unsupported key exchange group 0x%04x" % group)
        self._private = (group, private)
        return group, public

    def _shared_secret(self, group, peer):
        g, private = self._private
        if g != group:
            raise TLSError("illegal_parameter: key share for a group we didn't offer")
        if group == GROUP_X25519:
            if len(peer) != 32:
                raise TLSError("illegal_parameter: bad x25519 share")
            secret = crypto.x25519(private, peer)
            if secret == b"\x00" * 32:
                raise TLSError("illegal_parameter: x25519 share of low order")
            return secret
        try:
            return crypto.P256.ecdh(private, peer)
        except ValueError as e:
            raise TLSError("illegal_parameter: %s" % e)

    def _parse_server_hello(self, body):
        r = _Reader(body)
        r.take(2)
        random = r.take(32)
        session_id = r.vec8()
        suite = r.u16()
        if r.u8() != 0:
            raise TLSError("illegal_parameter: compression")
        exts = {}
        if not r.done():
            er = _Reader(r.vec16())
            while not er.done():
                kind = er.u16()
                exts[kind] = er.vec16()
        if session_id != self._session_id:
            raise TLSError("illegal_parameter: session id not echoed")
        if exts.get(43) != b"\x03\x04":
            raise TLSError("protocol_version: the server doesn't speak TLS 1.3")
        if suite not in SUITES:
            raise TLSError("illegal_parameter: cipher suite 0x%04x not offered" % suite)
        return random, suite, exts

    def handshake(self):
        self._session_id = crypto.random_bytes(32)
        self._client_random = crypto.random_bytes(32)
        self._sent_ccs = False
        share = self._new_share(GROUP_X25519)
        hello = self._client_hello([share])
        self._write_record(HANDSHAKE, hello)
        transcript = hello
        htype, body, raw = self._next_handshake()
        if htype != SERVER_HELLO:
            raise TLSError("unexpected_message: expected ServerHello")
        random, suite, exts = self._parse_server_hello(body)
        if random == HRR_RANDOM:
            # HelloRetryRequest: the server wants another group (or a cookie echoed)
            h = SUITES[suite][2]
            transcript = bytes([MESSAGE_HASH]) + b"\x00\x00" + bytes([h.size]) + h(transcript) + raw
            if 51 not in exts:
                raise TLSError("illegal_parameter: HelloRetryRequest without a group")
            group = struct.unpack(">H", exts[51][:2])[0]
            if group == GROUP_X25519 or group not in (GROUP_SECP256R1,):
                raise TLSError("illegal_parameter: HelloRetryRequest for group 0x%04x" % group)
            cookie = _Reader(exts[44]).vec16() if 44 in exts else None
            hello = self._client_hello([self._new_share(group)], cookie)
            self._write_record(CHANGE_CIPHER_SPEC, b"\x01")
            self._sent_ccs = True
            self._write_record(HANDSHAKE, hello)
            transcript += hello
            htype, body, raw = self._next_handshake()
            if htype != SERVER_HELLO:
                raise TLSError("unexpected_message: expected ServerHello after retry")
            random2, suite2, exts = self._parse_server_hello(body)
            if random2 == HRR_RANDOM or suite2 != suite:
                raise TLSError("illegal_parameter: second HelloRetryRequest or suite changed")
        transcript += raw
        self.suite = suite
        h = SUITES[suite][2]
        if 51 not in exts:
            raise TLSError("missing_extension: key_share")
        kr = _Reader(exts[51])
        group = kr.u16()
        peer = kr.vec16()
        self.group = group
        shared = self._shared_secret(group, peer)

        zeros = b"\x00" * h.size
        early = crypto.hkdf_extract(h, b"", zeros)
        derived = crypto.hkdf_expand_label(h, early, b"derived", h(b""), h.size)
        hs_secret = crypto.hkdf_extract(h, derived, shared)
        th = h(transcript)
        c_hs = crypto.hkdf_expand_label(h, hs_secret, b"c hs traffic", th, h.size)
        s_hs = crypto.hkdf_expand_label(h, hs_secret, b"s hs traffic", th, h.size)
        self._read = _Cipher(suite, s_hs)

        # EncryptedExtensions
        htype, body, raw = self._next_handshake()
        if htype != ENCRYPTED_EXTENSIONS:
            raise TLSError("unexpected_message: expected EncryptedExtensions")
        transcript += raw
        er = _Reader(_Reader(body).vec16())
        while not er.done():
            kind, data = er.u16(), er.vec16()
            if kind == 16:
                self.alpn_selected = _Reader(_Reader(data).vec16()).vec8()

        htype, body, raw = self._next_handshake()
        if htype == CERTIFICATE_REQUEST:
            raise TLSError("certificate_required: the server asked for a client certificate")
        if htype != CERTIFICATE:
            raise TLSError("unexpected_message: expected Certificate")
        transcript += raw
        cr = _Reader(body)
        cr.vec8()  # request context
        lr = _Reader(cr.vec24())
        chain = []
        while not lr.done():
            chain.append(lr.vec24())
            lr.vec16()  # per-certificate extensions
        try:
            self.certificate = x509.verify_chain(chain, self.store, self.host, self.now())
        except x509.CertificateError as e:
            raise TLSError("bad_certificate: %s" % e)

        htype, body, raw = self._next_handshake()
        if htype != CERTIFICATE_VERIFY:
            raise TLSError("unexpected_message: expected CertificateVerify")
        vr = _Reader(body)
        scheme = vr.u16()
        signature = vr.vec16()
        if scheme not in HANDSHAKE_SCHEMES:
            raise TLSError("illegal_parameter: signature scheme 0x%04x" % scheme)
        kind, sh, pss, curve = SCHEMES[scheme]
        content = b" " * 64 + b"TLS 1.3, server CertificateVerify\x00" + h(transcript)
        key = self.certificate.public_key
        if curve is not None and key[0] == "ec" and key[1] is not curve:
            raise TLSError("illegal_parameter: signature scheme doesn't match the key's curve")
        if not x509.verify_signature(key, kind, sh, content, signature, pss=pss):
            raise TLSError("decrypt_error: the server's CertificateVerify signature is wrong")
        transcript += raw

        htype, body, raw = self._next_handshake()
        if htype != FINISHED:
            raise TLSError("unexpected_message: expected Finished")
        expected = crypto.hmac(h, crypto.hkdf_expand_label(h, s_hs, b"finished", b"", h.size), h(transcript))
        if not crypto.constant_time_equal(body, expected):
            raise TLSError("decrypt_error: server Finished doesn't match")
        transcript += raw

        derived = crypto.hkdf_expand_label(h, hs_secret, b"derived", h(b""), h.size)
        master = crypto.hkdf_extract(h, derived, zeros)
        th = h(transcript)
        c_ap = crypto.hkdf_expand_label(h, master, b"c ap traffic", th, h.size)
        s_ap = crypto.hkdf_expand_label(h, master, b"s ap traffic", th, h.size)

        # Client Finished, under the client handshake keys (with the compatibility CCS first)
        if not self._sent_ccs:
            self._write_record(CHANGE_CIPHER_SPEC, b"\x01")
        self._write = _Cipher(suite, c_hs)
        verify = crypto.hmac(h, crypto.hkdf_expand_label(h, c_hs, b"finished", b"", h.size), th)
        self._write_record(HANDSHAKE, bytes([FINISHED]) + _u24(verify))
        if self._hs_buf:
            raise TLSError("unexpected_message: data after server Finished")
        self._write = _Cipher(suite, c_ap)
        self._read = _Cipher(suite, s_ap)
        return self

    # ── application data ──

    def sendall(self, data):
        if self._closed:
            raise TLSError("connection closed")
        self._write_record(APPLICATION_DATA, bytes(data))

    def recv(self, n=65536):
        """Up to n bytes of application data; b"" once the server closed the connection."""
        while not self._app:
            if self._closed:
                return b""
            try:
                ctype, data = self._read_record()
            except EOFError:
                return b""
            if ctype == APPLICATION_DATA:
                self._app += data
            elif ctype == HANDSHAKE:
                self._post_handshake(data)
            else:
                raise TLSError("unexpected_message: record type %d" % ctype)
        out, self._app = self._app[:n], self._app[n:]
        return out

    def _post_handshake(self, data):
        self._hs_buf += data
        while len(self._hs_buf) >= 4:
            length = int.from_bytes(self._hs_buf[1:4], "big")
            if len(self._hs_buf) < 4 + length:
                return
            htype, body = self._hs_buf[0], self._hs_buf[4:4 + length]
            self._hs_buf = self._hs_buf[4 + length:]
            if htype == NEW_SESSION_TICKET:
                continue  # no resumption
            if htype == KEY_UPDATE:
                self._read = self._read.next_generation()
                if body[:1] == b"\x01":
                    self._write_record(HANDSHAKE, bytes([KEY_UPDATE]) + _u24(b"\x00"))
                    self._write = self._write.next_generation()
                continue
            raise TLSError("unexpected_message: post-handshake message %d" % htype)

    def close(self):
        try:
            if not self._closed and self._write is not None:
                self._write_record(ALERT, b"\x01\x00")
        except Exception:
            pass
        self._closed = True
        try:
            self.sock.close()
        except Exception:
            pass


def connect(host, port, store, timeout=15.0, now=None, sock=None):
    """A handshaken TLSConnection to host:port (sock: an already connected socket, e.g. through a
    proxy's CONNECT, for tests)."""
    if sock is None:
        sock = socket.create_connection((host, port), timeout=timeout)
    else:
        sock.settimeout(timeout)
    conn = TLSConnection(sock, host, store, now=now)
    try:
        return conn.handshake()
    except Exception:
        try:
            sock.close()
        except Exception:
            pass
        raise
