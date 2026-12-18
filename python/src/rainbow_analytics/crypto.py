"""Cryptography for the TLS client, in plain Python.

The Sims 4 ships Python 3.7 without OpenSSL: there is no ``ssl`` module and no ``_hashlib``, so
``hashlib`` may have only some of its built-in hashes or none at all. Everything the TLS 1.3 client
needs is here, written from the RFCs and checked against their test vectors (tests/test_crypto.py):

  - SHA-256, SHA-384, SHA-512 (FIPS 180-4), HMAC (RFC 2104), HKDF (RFC 5869)
  - X25519 (RFC 7748) and P-256 ECDH for the key exchange
  - ChaCha20-Poly1305 (RFC 8439) and AES-GCM (FIPS 197, SP 800-38D) for the records
  - ECDSA verification on P-256 and P-384, RSA PKCS#1 v1.5 and PSS verification (RFC 8017),
    for certificates and the server's CertificateVerify

Only public data is verified with these, and the client's secrets live for one connection, so
the usual worry about pure-Python timing (secret-dependent branches) is limited to the ephemeral
key exchange. When the game's Python does have ``hashlib`` hashes, they are used instead of the
pure versions because they are much faster.

Part of Rainbow Analytics for The Sims 4 (sdk/mods/sims4). MIT License, Chroma Golem Inc.
"""

import os
import struct

# ─── SHA-2 ─────────────────────────────────────────────────

_K256 = (
    0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
    0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
    0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
    0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
    0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
    0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
    0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
    0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
)

_K512 = (
    0x428a2f98d728ae22, 0x7137449123ef65cd, 0xb5c0fbcfec4d3b2f, 0xe9b5dba58189dbbc, 0x3956c25bf348b538,
    0x59f111f1b605d019, 0x923f82a4af194f9b, 0xab1c5ed5da6d8118, 0xd807aa98a3030242, 0x12835b0145706fbe,
    0x243185be4ee4b28c, 0x550c7dc3d5ffb4e2, 0x72be5d74f27b896f, 0x80deb1fe3b1696b1, 0x9bdc06a725c71235,
    0xc19bf174cf692694, 0xe49b69c19ef14ad2, 0xefbe4786384f25e3, 0x0fc19dc68b8cd5b5, 0x240ca1cc77ac9c65,
    0x2de92c6f592b0275, 0x4a7484aa6ea6e483, 0x5cb0a9dcbd41fbd4, 0x76f988da831153b5, 0x983e5152ee66dfab,
    0xa831c66d2db43210, 0xb00327c898fb213f, 0xbf597fc7beef0ee4, 0xc6e00bf33da88fc2, 0xd5a79147930aa725,
    0x06ca6351e003826f, 0x142929670a0e6e70, 0x27b70a8546d22ffc, 0x2e1b21385c26c926, 0x4d2c6dfc5ac42aed,
    0x53380d139d95b3df, 0x650a73548baf63de, 0x766a0abb3c77b2a8, 0x81c2c92e47edaee6, 0x92722c851482353b,
    0xa2bfe8a14cf10364, 0xa81a664bbc423001, 0xc24b8b70d0f89791, 0xc76c51a30654be30, 0xd192e819d6ef5218,
    0xd69906245565a910, 0xf40e35855771202a, 0x106aa07032bbd1b8, 0x19a4c116b8d2d0c8, 0x1e376c085141ab53,
    0x2748774cdf8eeb99, 0x34b0bcb5e19b48a8, 0x391c0cb3c5c95a63, 0x4ed8aa4ae3418acb, 0x5b9cca4f7763e373,
    0x682e6ff3d6b2b8a3, 0x748f82ee5defb2fc, 0x78a5636f43172f60, 0x84c87814a1f0ab72, 0x8cc702081a6439ec,
    0x90befffa23631e28, 0xa4506cebde82bde9, 0xbef9a3f7b2c67915, 0xc67178f2e372532b, 0xca273eceea26619c,
    0xd186b8c721c0c207, 0xeada7dd6cde0eb1e, 0xf57d4f7fee6ed178, 0x06f067aa72176fba, 0x0a637dc5a2c898a6,
    0x113f9804bef90dae, 0x1b710b35131c471b, 0x28db77f523047d84, 0x32caab7b40c72493, 0x3c9ebe0a15c9bebc,
    0x431d67c49c100d4c, 0x4cc5d4becb3e42b6, 0x597f299cfc657e2a, 0x5fcb6fab3ad6faec, 0x6c44198c4a475817,
)

_M32 = 0xFFFFFFFF
_M64 = 0xFFFFFFFFFFFFFFFF


def _sha256_pure(data):
    h = [0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19]
    length = len(data)
    data = bytes(data) + b"\x80" + b"\x00" * ((55 - length) % 64) + struct.pack(">Q", length * 8)
    k = _K256
    for off in range(0, len(data), 64):
        w = list(struct.unpack(">16I", data[off:off + 64]))
        for i in range(16, 64):
            x, y = w[i - 15], w[i - 2]
            s0 = ((x >> 7) | (x << 25)) ^ ((x >> 18) | (x << 14)) ^ (x >> 3)
            s1 = ((y >> 17) | (y << 15)) ^ ((y >> 19) | (y << 13)) ^ (y >> 10)
            w.append((w[i - 16] + s0 + w[i - 7] + s1) & _M32)
        a, b, c, d, e, f, g, hh = h
        for i in range(64):
            s1 = ((e >> 6) | (e << 26)) ^ ((e >> 11) | (e << 21)) ^ ((e >> 25) | (e << 7))
            ch = (e & f) ^ (~e & g)
            t1 = (hh + (s1 & _M32) + ch + k[i] + w[i]) & _M32
            s0 = ((a >> 2) | (a << 30)) ^ ((a >> 13) | (a << 19)) ^ ((a >> 22) | (a << 10))
            maj = (a & b) ^ (a & c) ^ (b & c)
            t2 = ((s0 & _M32) + maj) & _M32
            hh, g, f, e, d, c, b, a = g, f, e, (d + t1) & _M32, c, b, a, (t1 + t2) & _M32
        h = [(x + y) & _M32 for x, y in zip(h, (a, b, c, d, e, f, g, hh))]
    return struct.pack(">8I", *h)


def _sha512_family(data, h, out_words):
    length = len(data)
    data = bytes(data) + b"\x80" + b"\x00" * ((111 - length) % 128) + struct.pack(">QQ", 0, length * 8)
    k = _K512
    for off in range(0, len(data), 128):
        w = list(struct.unpack(">16Q", data[off:off + 128]))
        for i in range(16, 80):
            x, y = w[i - 15], w[i - 2]
            s0 = ((x >> 1) | (x << 63)) ^ ((x >> 8) | (x << 56)) ^ (x >> 7)
            s1 = ((y >> 19) | (y << 45)) ^ ((y >> 61) | (y << 3)) ^ (y >> 6)
            w.append((w[i - 16] + s0 + w[i - 7] + s1) & _M64)
        a, b, c, d, e, f, g, hh = h
        for i in range(80):
            s1 = ((e >> 14) | (e << 50)) ^ ((e >> 18) | (e << 46)) ^ ((e >> 41) | (e << 23))
            ch = (e & f) ^ (~e & g)
            t1 = (hh + (s1 & _M64) + ch + k[i] + w[i]) & _M64
            s0 = ((a >> 28) | (a << 36)) ^ ((a >> 34) | (a << 30)) ^ ((a >> 39) | (a << 25))
            maj = (a & b) ^ (a & c) ^ (b & c)
            t2 = ((s0 & _M64) + maj) & _M64
            hh, g, f, e, d, c, b, a = g, f, e, (d + t1) & _M64, c, b, a, (t1 + t2) & _M64
        h = [(x + y) & _M64 for x, y in zip(h, (a, b, c, d, e, f, g, hh))]
    return struct.pack(">%dQ" % out_words, *h[:out_words])


def _sha384_pure(data):
    return _sha512_family(data, [
        0xcbbb9d5dc1059ed8, 0x629a292a367cd507, 0x9159015a3070dd17, 0x152fecd8f70e5939,
        0x67332667ffc00b31, 0x8eb44a8768581511, 0xdb0c2e0d64f98fa7, 0x47b5481dbefa4fa4], 6)


def _sha512_pure(data):
    return _sha512_family(data, [
        0x6a09e667f3bcc908, 0xbb67ae8584caa73b, 0x3c6ef372fe94f82b, 0xa54ff53a5f1d36f1,
        0x510e527fade682d1, 0x9b05688c2b3e6c1f, 0x1f83d9abfb41bd6b, 0x5be0cd19137e2179], 8)


def _native(name, pure):
    """hashlib's version when the game's Python has it (and it gives the right answer)."""
    if os.environ.get("RAINBOW_PURE_CRYPTO") == "1":
        return pure
    try:
        import hashlib
        fn = getattr(hashlib, name)
        if fn(b"abc").digest() == pure(b"abc"):
            return lambda data: fn(bytes(data)).digest()
    except Exception:
        pass
    return pure


sha256 = _native("sha256", _sha256_pure)
sha384 = _native("sha384", _sha384_pure)
sha512 = _native("sha512", _sha512_pure)


class Hash(object):
    """A hash function with what HMAC and TLS need to know about it."""

    def __init__(self, name, fn, size, block):
        self.name, self.fn, self.size, self.block = name, fn, size, block

    def __call__(self, data):
        return self.fn(data)


SHA256 = Hash("sha256", sha256, 32, 64)
SHA384 = Hash("sha384", sha384, 48, 128)
SHA512 = Hash("sha512", sha512, 64, 128)


def hmac(h, key, msg):
    if len(key) > h.block:
        key = h(key)
    key = bytes(key) + b"\x00" * (h.block - len(key))
    inner = bytes(b ^ 0x36 for b in key)
    outer = bytes(b ^ 0x5c for b in key)
    return h(outer + h(inner + bytes(msg)))


def hkdf_extract(h, salt, ikm):
    return hmac(h, salt if salt else b"\x00" * h.size, ikm)


def hkdf_expand(h, prk, info, length):
    out, block, i = b"", b"", 1
    while len(out) < length:
        block = hmac(h, prk, block + info + bytes([i]))
        out += block
        i += 1
    return out[:length]


def hkdf_expand_label(h, secret, label, context, length):
    full = b"tls13 " + label
    info = struct.pack(">H", length) + bytes([len(full)]) + full + bytes([len(context)]) + context
    return hkdf_expand(h, secret, info, length)


def constant_time_equal(a, b):
    if len(a) != len(b):
        return False
    diff = 0
    for x, y in zip(a, b):
        diff |= x ^ y
    return diff == 0


def random_bytes(n):
    """Operating-system randomness. Raises when there is none: never fall back to random."""
    data = os.urandom(n)
    if len(data) != n:
        raise OSError("short read from os.urandom")
    return data


# ─── X25519 (RFC 7748) ─────────────────────────────────────

_P25519 = 2 ** 255 - 19
_A24 = 121665


def x25519(scalar, u_bytes):
    k = bytearray(scalar)
    k[0] &= 248
    k[31] &= 127
    k[31] |= 64
    k = int.from_bytes(bytes(k), "little")
    u = int.from_bytes(u_bytes, "little") & ((1 << 255) - 1)
    p = _P25519
    x1, x2, z2, x3, z3, swap = u, 1, 0, u, 1, 0
    for t in range(254, -1, -1):
        bit = (k >> t) & 1
        swap ^= bit
        if swap:
            x2, x3, z2, z3 = x3, x2, z3, z2
        swap = bit
        a = (x2 + z2) % p
        aa = a * a % p
        b = (x2 - z2) % p
        bb = b * b % p
        e = (aa - bb) % p
        c = (x3 + z3) % p
        d = (x3 - z3) % p
        da = d * a % p
        cb = c * b % p
        x3 = (da + cb) % p
        x3 = x3 * x3 % p
        z3 = (da - cb) % p
        z3 = x1 * (z3 * z3 % p) % p
        x2 = aa * bb % p
        z2 = e * ((aa + _A24 * e) % p) % p
    if swap:
        x2, x3, z2, z3 = x3, x2, z3, z2
    out = x2 * pow(z2, p - 2, p) % p
    return out.to_bytes(32, "little")


def x25519_keypair():
    private = random_bytes(32)
    return private, x25519(private, (9).to_bytes(32, "little"))


# ─── NIST curves (P-256, P-384) ────────────────────────────


class Curve(object):
    def __init__(self, name, p, b, n, gx, gy, size, h):
        self.name, self.p, self.a, self.b, self.n = name, p, p - 3, b, n
        self.g = (gx, gy)
        self.size = size
        self.hash = h

    def on_curve(self, point):
        x, y = point
        p = self.p
        return 0 <= x < p and 0 <= y < p and (y * y - (x * x * x + self.a * x + self.b)) % p == 0

    # Jacobian coordinates (X, Y, Z) with x = X/Z^2, y = Y/Z^3; None is the point at infinity
    def _double(self, P):
        if P is None:
            return None
        X, Y, Z = P
        p = self.p
        if Y == 0:
            return None
        zz = Z * Z % p
        m = 3 * (X - zz) * (X + zz) % p  # a = -3
        yy = Y * Y % p
        s = 4 * X * yy % p
        x3 = (m * m - 2 * s) % p
        y3 = (m * (s - x3) - 8 * yy * yy) % p
        z3 = 2 * Y * Z % p
        return (x3, y3, z3)

    def _add(self, P, Q):
        if P is None:
            return Q
        if Q is None:
            return P
        p = self.p
        X1, Y1, Z1 = P
        X2, Y2, Z2 = Q
        z1z1 = Z1 * Z1 % p
        z2z2 = Z2 * Z2 % p
        u1 = X1 * z2z2 % p
        u2 = X2 * z1z1 % p
        s1 = Y1 * Z2 * z2z2 % p
        s2 = Y2 * Z1 * z1z1 % p
        if u1 == u2:
            if s1 != s2:
                return None
            return self._double(P)
        h = (u2 - u1) % p
        r = (s2 - s1) % p
        hh = h * h % p
        hhh = h * hh % p
        v = u1 * hh % p
        x3 = (r * r - hhh - 2 * v) % p
        y3 = (r * (v - x3) - s1 * hhh) % p
        z3 = h * Z1 * Z2 % p
        return (x3, y3, z3)

    def _affine(self, P):
        if P is None:
            return None
        X, Y, Z = P
        p = self.p
        zi = pow(Z, p - 2, p)
        zi2 = zi * zi % p
        return (X * zi2 % p, Y * zi2 * zi % p)

    def multiply(self, k, point):
        R = None
        Q = (point[0], point[1], 1)
        for bit in bin(k)[2:]:
            R = self._double(R)
            if bit == "1":
                R = self._add(R, Q)
        return self._affine(R)

    def _shamir(self, u1, P, u2, Q):
        """u1*P + u2*Q in one pass."""
        Pj = (P[0], P[1], 1)
        Qj = (Q[0], Q[1], 1)
        PQ = self._add(Pj, Qj)
        R = None
        for i in range(max(u1.bit_length(), u2.bit_length()) - 1, -1, -1):
            R = self._double(R)
            b1, b2 = (u1 >> i) & 1, (u2 >> i) & 1
            if b1 and b2:
                R = self._add(R, PQ)
            elif b1:
                R = self._add(R, Pj)
            elif b2:
                R = self._add(R, Qj)
        return self._affine(R)

    def decode_point(self, data):
        if len(data) != 1 + 2 * self.size or data[0] != 4:
            raise ValueError("only uncompressed points are supported")
        point = (int.from_bytes(data[1:1 + self.size], "big"), int.from_bytes(data[1 + self.size:], "big"))
        if not self.on_curve(point):
            raise ValueError("point is not on " + self.name)
        return point

    def encode_point(self, point):
        return b"\x04" + point[0].to_bytes(self.size, "big") + point[1].to_bytes(self.size, "big")

    def verify(self, public_point, digest, r, s):
        n = self.n
        if not (1 <= r < n and 1 <= s < n):
            return False
        e = int.from_bytes(digest, "big")
        excess = len(digest) * 8 - n.bit_length()
        if excess > 0:
            e >>= excess
        w = pow(s, n - 2, n)
        point = self._shamir(e * w % n, self.g, r * w % n, public_point)
        return point is not None and point[0] % n == r

    def keypair(self):
        while True:
            d = int.from_bytes(random_bytes(self.size), "big")
            if 1 <= d < self.n:
                break
        return d, self.encode_point(self.multiply(d, self.g))

    def ecdh(self, private, peer_bytes):
        point = self.multiply(private, self.decode_point(peer_bytes))
        if point is None:
            raise ValueError("bad ECDH share")
        return point[0].to_bytes(self.size, "big")


P256 = Curve(
    "P-256",
    0xffffffff00000001000000000000000000000000ffffffffffffffffffffffff,
    0x5ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604b,
    0xffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551,
    0x6b17d1f2e12c4247f8bce6e563a440f277037d812deb33a0f4a13945d898c296,
    0x4fe342e2fe1a7f9b8ee7eb4a7c0f9e162bce33576b315ececbb6406837bf51f5,
    32, SHA256)

P384 = Curve(
    "P-384",
    0xfffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffeffffffff0000000000000000ffffffff,
    0xb3312fa7e23ee7e4988e056be3f82d19181d9c6efe8141120314088f5013875ac656398d8a2ed19d2a85c8edd3ec2aef,
    0xffffffffffffffffffffffffffffffffffffffffffffffffc7634d81f4372ddf581a0db248b0a77aecec196accc52973,
    0xaa87ca22be8b05378eb1c71ef320ad746e1d3b628ba79b9859f741e082542a385502f25dbf55296c3a545e3872760ab7,
    0x3617de4a96262c6f5d9e98bf9292dc29f8f41dbd289a147ce9da3113b5f0b8c00a60b1ce1d7e819d7a431d7c90ea0e5f,
    48, SHA384)

P521 = Curve(
    "P-521",
    2 ** 521 - 1,
    0x0051953eb9618e1c9a1f929a21a0b68540eea2da725b99b315f3b8b489918ef109e156193951ec7e937b1652c0bd3bb1bf073573df883d2c34f1ef451fd46b503f00,
    0x01fffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffa51868783bf2f966b7fcc0148f709a5d03bb5c9b8899c47aebb6fb71e91386409,
    0x00c6858e06b70404e9cd9e3ecb662395b4429c648139053fb521f828af606b4d3dbaa14b5e77efe75928fe1dc127a2ffa8de3348b3c1856a429bf97e7e31c2e5bd66,
    0x011839296a789a3bc0045c8a5fb42c7d1bd998f54449579b446817afbd17273e662c97ee72995ef42640c550b9013fad0761353c7086a272c24088be94769fd16650,
    66, SHA512)

CURVES = {"1.2.840.10045.3.1.7": P256, "1.3.132.0.34": P384, "1.3.132.0.35": P521}


# ─── RSA verification (RFC 8017) ───────────────────────────

_DIGEST_INFO = {
    "sha256": bytes.fromhex("3031300d060960864801650304020105000420"),
    "sha384": bytes.fromhex("3041300d060960864801650304020205000430"),
    "sha512": bytes.fromhex("3051300d060960864801650304020305000440"),
}


def _rsa_public(n, e, signature):
    k = (n.bit_length() + 7) // 8
    if len(signature) != k:
        return None, k
    s = int.from_bytes(signature, "big")
    if s >= n:
        return None, k
    return pow(s, e, n).to_bytes(k, "big"), k


def rsa_pkcs1_verify(n, e, h, message, signature):
    em, k = _rsa_public(n, e, signature)
    if em is None:
        return False
    t = _DIGEST_INFO[h.name] + h(message)
    if k < len(t) + 11:
        return False
    expected = b"\x00\x01" + b"\xff" * (k - len(t) - 3) + b"\x00" + t
    return constant_time_equal(em, expected)


def _mgf1(h, seed, length):
    out, counter = b"", 0
    while len(out) < length:
        out += h(seed + struct.pack(">I", counter))
        counter += 1
    return out[:length]


def rsa_pss_verify(n, e, h, message, signature, salt_length=None):
    if salt_length is None:
        salt_length = h.size
    em_full, k = _rsa_public(n, e, signature)
    if em_full is None:
        return False
    mod_bits = n.bit_length() - 1
    em_len = (mod_bits + 7) // 8
    em = em_full[-em_len:]
    if len(em_full) > em_len and any(em_full[:len(em_full) - em_len]):
        return False
    m_hash = h(message)
    if em_len < h.size + salt_length + 2 or em[-1] != 0xbc:
        return False
    masked_db, digest = em[:em_len - h.size - 1], em[em_len - h.size - 1:-1]
    zero_bits = 8 * em_len - mod_bits
    if masked_db[0] >> (8 - zero_bits) if zero_bits else 0:
        return False
    db = bytearray(a ^ b for a, b in zip(masked_db, _mgf1(h, digest, len(masked_db))))
    if zero_bits:
        db[0] &= 0xFF >> zero_bits
    pad_len = em_len - h.size - salt_length - 2
    if any(db[:pad_len]) or db[pad_len] != 1:
        return False
    salt = bytes(db[len(db) - salt_length:]) if salt_length else b""
    return constant_time_equal(h(b"\x00" * 8 + m_hash + salt), digest)


# ─── ChaCha20-Poly1305 (RFC 8439) ──────────────────────────


def _chacha_block(key_words, counter, nonce_words):
    state = [0x61707865, 0x3320646e, 0x79622d32, 0x6b206574] + key_words + [counter & _M32] + nonce_words
    x = list(state)
    for _ in range(10):
        for a, b, c, d in ((0, 4, 8, 12), (1, 5, 9, 13), (2, 6, 10, 14), (3, 7, 11, 15),
                           (0, 5, 10, 15), (1, 6, 11, 12), (2, 7, 8, 13), (3, 4, 9, 14)):
            xa, xb, xc, xd = x[a], x[b], x[c], x[d]
            xa = (xa + xb) & _M32
            xd ^= xa
            xd = ((xd << 16) | (xd >> 16)) & _M32
            xc = (xc + xd) & _M32
            xb ^= xc
            xb = ((xb << 12) | (xb >> 20)) & _M32
            xa = (xa + xb) & _M32
            xd ^= xa
            xd = ((xd << 8) | (xd >> 24)) & _M32
            xc = (xc + xd) & _M32
            xb ^= xc
            xb = ((xb << 7) | (xb >> 25)) & _M32
            x[a], x[b], x[c], x[d] = xa, xb, xc, xd
    return struct.pack("<16I", *[(x[i] + state[i]) & _M32 for i in range(16)])


def chacha20(key, counter, nonce, data):
    key_words = list(struct.unpack("<8I", key))
    nonce_words = list(struct.unpack("<3I", nonce))
    out = bytearray()
    for off in range(0, len(data), 64):
        block = _chacha_block(key_words, counter + off // 64, nonce_words)
        chunk = data[off:off + 64]
        n = len(chunk)
        out += (int.from_bytes(chunk, "little") ^ int.from_bytes(block[:n], "little")).to_bytes(n, "little")
    return bytes(out)


def poly1305(key, msg):
    r = int.from_bytes(key[:16], "little") & 0x0ffffffc0ffffffc0ffffffc0fffffff
    s = int.from_bytes(key[16:32], "little")
    p = (1 << 130) - 5
    acc = 0
    for off in range(0, len(msg), 16):
        chunk = msg[off:off + 16]
        acc = (acc + int.from_bytes(chunk + b"\x01", "little")) * r % p
    return ((acc + s) & ((1 << 128) - 1)).to_bytes(16, "little")


def _pad16(n):
    return b"\x00" * ((16 - n % 16) % 16)


def _poly_tag(otk, aad, ct):
    mac_data = aad + _pad16(len(aad)) + ct + _pad16(len(ct)) + struct.pack("<QQ", len(aad), len(ct))
    return poly1305(otk, mac_data)


class ChaCha20Poly1305(object):
    key_size = 32
    tag_size = 16

    def __init__(self, key):
        self.key = bytes(key)

    def encrypt(self, nonce, plaintext, aad):
        otk = chacha20(self.key, 0, nonce, b"\x00" * 32)
        ct = chacha20(self.key, 1, nonce, plaintext)
        return ct + _poly_tag(otk, aad, ct)

    def decrypt(self, nonce, data, aad):
        if len(data) < 16:
            raise ValueError("record too short")
        ct, tag = data[:-16], data[-16:]
        otk = chacha20(self.key, 0, nonce, b"\x00" * 32)
        if not constant_time_equal(_poly_tag(otk, aad, ct), tag):
            raise ValueError("bad record MAC")
        return chacha20(self.key, 1, nonce, ct)


# ─── AES-GCM (FIPS 197, NIST SP 800-38D) ───────────────────


def _build_aes_tables():
    sbox = [0] * 256
    p = q = 1
    while True:
        # p *= 3 in GF(2^8)
        p = p ^ ((p << 1) & 0xFF) ^ (0x1B if p & 0x80 else 0)
        # q /= 3
        q ^= q << 1
        q ^= q << 2
        q ^= q << 4
        q &= 0xFF
        if q & 0x80:
            q ^= 0x09
        x = q ^ ((q << 1) | (q >> 7)) ^ ((q << 2) | (q >> 6)) ^ ((q << 3) | (q >> 5)) ^ ((q << 4) | (q >> 4))
        sbox[p] = (x ^ 0x63) & 0xFF
        if p == 1:
            break
    sbox[0] = 0x63

    def xtime(a):
        return ((a << 1) ^ 0x1B) & 0xFF if a & 0x80 else a << 1

    t0 = []
    for i in range(256):
        s = sbox[i]
        s2 = xtime(s)
        s3 = s2 ^ s
        t0.append((s2 << 24) | (s << 16) | (s << 8) | s3)
    t1 = [((v >> 8) | (v << 24)) & _M32 for v in t0]
    t2 = [((v >> 16) | (v << 16)) & _M32 for v in t0]
    t3 = [((v >> 24) | (v << 8)) & _M32 for v in t0]
    return sbox, t0, t1, t2, t3


_AES_TABLES = []


def _aes_tables():
    if not _AES_TABLES:
        _AES_TABLES.append(_build_aes_tables())
    return _AES_TABLES[0]


class _AES(object):
    def __init__(self, key):
        sbox = _aes_tables()[0]
        nk = len(key) // 4
        if nk not in (4, 8):
            raise ValueError("AES-128 and AES-256 only")
        self.rounds = nk + 6
        w = list(struct.unpack(">%dI" % nk, key))
        rcon = 1
        for i in range(nk, 4 * (self.rounds + 1)):
            t = w[i - 1]
            if i % nk == 0:
                t = ((t << 8) | (t >> 24)) & _M32
                t = (sbox[t >> 24] << 24) | (sbox[(t >> 16) & 0xFF] << 16) | (sbox[(t >> 8) & 0xFF] << 8) | sbox[t & 0xFF]
                t ^= rcon << 24
                rcon = ((rcon << 1) ^ 0x1B) & 0xFF if rcon & 0x80 else rcon << 1
            elif nk > 6 and i % nk == 4:
                t = (sbox[t >> 24] << 24) | (sbox[(t >> 16) & 0xFF] << 16) | (sbox[(t >> 8) & 0xFF] << 8) | sbox[t & 0xFF]
            w.append(w[i - nk] ^ t)
        self.w = w

    def encrypt_block(self, block):
        sbox, t0, t1, t2, t3 = _aes_tables()
        w = self.w
        s0, s1, s2, s3 = struct.unpack(">4I", block)
        s0 ^= w[0]
        s1 ^= w[1]
        s2 ^= w[2]
        s3 ^= w[3]
        k = 4
        for _ in range(self.rounds - 1):
            n0 = t0[s0 >> 24] ^ t1[(s1 >> 16) & 0xFF] ^ t2[(s2 >> 8) & 0xFF] ^ t3[s3 & 0xFF] ^ w[k]
            n1 = t0[s1 >> 24] ^ t1[(s2 >> 16) & 0xFF] ^ t2[(s3 >> 8) & 0xFF] ^ t3[s0 & 0xFF] ^ w[k + 1]
            n2 = t0[s2 >> 24] ^ t1[(s3 >> 16) & 0xFF] ^ t2[(s0 >> 8) & 0xFF] ^ t3[s1 & 0xFF] ^ w[k + 2]
            n3 = t0[s3 >> 24] ^ t1[(s0 >> 16) & 0xFF] ^ t2[(s1 >> 8) & 0xFF] ^ t3[s2 & 0xFF] ^ w[k + 3]
            s0, s1, s2, s3 = n0, n1, n2, n3
            k += 4

        def last(a, b, c, d, rk):
            return ((sbox[a >> 24] << 24) | (sbox[(b >> 16) & 0xFF] << 16) | (sbox[(c >> 8) & 0xFF] << 8) | sbox[d & 0xFF]) ^ rk

        return struct.pack(">4I", last(s0, s1, s2, s3, w[k]), last(s1, s2, s3, s0, w[k + 1]),
                           last(s2, s3, s0, s1, w[k + 2]), last(s3, s0, s1, s2, w[k + 3]))


_GCM_R = 0xE1 << 120


def _gf_mult(x, y):
    z = 0
    v = y
    for i in range(127, -1, -1):
        if (x >> i) & 1:
            z ^= v
        v = (v >> 1) ^ _GCM_R if v & 1 else v >> 1
    return z


class _GHash(object):
    """GHASH with 4-bit tables (Shoup), about 30 times faster than bit by bit."""

    def __init__(self, h):
        # table[i] = i * H for the 16 four-bit values, as polynomials (bit 127 = x^0)
        self.table = [_gf_mult(i << 124, h) for i in range(16)]
        reduce = []
        for i in range(16):
            # what shifting right by 4 drops off the low end, folded back by R
            r = 0
            for bit in range(4):
                if (i >> bit) & 1:
                    r ^= _GCM_R >> (3 - bit)
            reduce.append(r)
        self.reduce = reduce

    def mult(self, x):
        table, reduce = self.table, self.reduce
        z = 0
        for shift in range(0, 128, 4):
            nibble = (x >> shift) & 0xF
            low = z & 0xF
            z = (z >> 4) ^ reduce[low]
            z ^= table[nibble]
        return z

    def digest(self, aad, ct):
        y = 0
        for data in (aad, ct):
            for off in range(0, len(data), 16):
                block = data[off:off + 16]
                if len(block) < 16:
                    block = block + b"\x00" * (16 - len(block))
                y = self.mult(y ^ int.from_bytes(block, "big"))
        y = self.mult(y ^ ((len(aad) * 8) << 64 | (len(ct) * 8)))
        return y


class AESGCM(object):
    tag_size = 16

    def __init__(self, key):
        self.key_size = len(key)
        self.aes = _AES(bytes(key))
        self.ghash = _GHash(int.from_bytes(self.aes.encrypt_block(b"\x00" * 16), "big"))

    def _ctr(self, j0, data):
        out = bytearray()
        counter = int.from_bytes(j0[12:], "big")
        prefix = j0[:12]
        for off in range(0, len(data), 16):
            counter = (counter + 1) & _M32
            ks = self.aes.encrypt_block(prefix + struct.pack(">I", counter))
            chunk = data[off:off + 16]
            n = len(chunk)
            out += (int.from_bytes(chunk, "big") ^ int.from_bytes(ks[:n], "big")).to_bytes(n, "big")
        return bytes(out)

    def _tag(self, j0, aad, ct):
        s = self.ghash.digest(aad, ct)
        ek = int.from_bytes(self.aes.encrypt_block(j0), "big")
        return (s ^ ek).to_bytes(16, "big")

    def encrypt(self, nonce, plaintext, aad):
        j0 = bytes(nonce) + b"\x00\x00\x00\x01"
        ct = self._ctr(j0, plaintext)
        return ct + self._tag(j0, aad, ct)

    def decrypt(self, nonce, data, aad):
        if len(data) < 16:
            raise ValueError("record too short")
        ct, tag = data[:-16], data[-16:]
        j0 = bytes(nonce) + b"\x00\x00\x00\x01"
        if not constant_time_equal(self._tag(j0, aad, ct), tag):
            raise ValueError("bad record MAC")
        return self._ctr(j0, ct)
