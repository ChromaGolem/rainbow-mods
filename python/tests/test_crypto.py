"""Known-answer tests for crypto.py, from the RFCs and NIST examples. Runs on Python 3.7 (the
game's) and newer: python -m unittest discover -s sdk/mods/sims4/tests"""

import os
import unittest

import _paths  # noqa: F401  (puts src/ on sys.path)
from rainbow_analytics import crypto as c


class ShaTests(unittest.TestCase):
    def test_pure_sha2_matches_known_answers(self):
        self.assertEqual(c._sha256_pure(b"abc").hex(), "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")
        self.assertEqual(c._sha256_pure(b"").hex(), "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")
        self.assertEqual(c._sha384_pure(b"abc").hex(), "cb00753f45a35e8bb5a03d699ac65007272c32ab0eded1631a8b605a43ff5bed8086072ba1e7cc2358baeca134c825a7")
        self.assertEqual(c._sha512_pure(b"abc").hex(), "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f")

    def test_pure_sha2_on_every_padding_length(self):
        import hashlib
        for n in range(0, 300, 7):
            data = os.urandom(n)
            self.assertEqual(c._sha256_pure(data), hashlib.sha256(data).digest())
            self.assertEqual(c._sha384_pure(data), hashlib.sha384(data).digest())

    def test_hmac_and_hkdf(self):
        # RFC 4231 case 2
        self.assertEqual(c.hmac(c.SHA256, b"Jefe", b"what do ya want for nothing?").hex(),
                         "5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843")
        # RFC 5869 case 1
        prk = c.hkdf_extract(c.SHA256, bytes.fromhex("000102030405060708090a0b0c"), b"\x0b" * 22)
        self.assertEqual(prk.hex(), "077709362c2e32df0ddc3f0dc47bba6390b6c73bb50f9c3122ec844ad7c2b3e5")
        okm = c.hkdf_expand(c.SHA256, prk, bytes.fromhex("f0f1f2f3f4f5f6f7f8f9"), 42)
        self.assertEqual(okm.hex(), "3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf34007208d5b887185865")


class X25519Tests(unittest.TestCase):
    def test_rfc7748_vectors(self):
        k = bytes.fromhex("a546e36bf0527c9d3b16154b82465edd62144c0ac1fc5a18506a2244ba449ac4")
        u = bytes.fromhex("e6db6867583030db3594c1a424b15f7c726624ec26b3353b10a903a6d0ab1c4c")
        self.assertEqual(c.x25519(k, u).hex(), "c3da55379de9c6908e94ea4df28d084f32eccf03491c71f754b4075577a28552")
        alice = bytes.fromhex("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a")
        bob_pub = bytes.fromhex("de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f")
        self.assertEqual(c.x25519(alice, bob_pub).hex(), "4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742")


class CurveTests(unittest.TestCase):
    def test_generators_are_on_their_curves(self):
        self.assertTrue(c.P256.on_curve(c.P256.g))
        self.assertTrue(c.P384.on_curve(c.P384.g))
        self.assertTrue(c.P521.on_curve(c.P521.g))
        self.assertIsNone(c.P521.multiply(c.P521.n, c.P521.g))
        self.assertIsNone(c.P256._affine(c.P256._add(None, None)))
        self.assertIsNone(c.P256.multiply(c.P256.n, c.P256.g))

    def test_ecdh_agrees(self):
        d1, q1 = c.P256.keypair()
        d2, q2 = c.P256.keypair()
        self.assertEqual(c.P256.ecdh(d1, q2), c.P256.ecdh(d2, q1))

    def test_ecdsa_against_our_own_signer(self):
        for curve in (c.P256, c.P384, c.P521):
            d, q = curve.keypair()
            point = curve.decode_point(q)
            digest = curve.hash(b"hello")
            r, s = _sign(curve, d, digest)
            self.assertTrue(curve.verify(point, digest, r, s))
            self.assertFalse(curve.verify(point, curve.hash(b"hellp"), r, s))
            self.assertFalse(curve.verify(point, digest, r, (s + 1) % curve.n))

    def test_rejects_points_off_the_curve(self):
        g = c.P256.encode_point(c.P256.g)
        bad = g[:-1] + bytes([g[-1] ^ 1])
        with self.assertRaises(ValueError):
            c.P256.decode_point(bad)


def _sign(curve, d, digest):
    n = curve.n
    e = int.from_bytes(digest, "big") >> max(0, len(digest) * 8 - n.bit_length())
    while True:
        k = int.from_bytes(os.urandom(curve.size), "big") % n
        if not k:
            continue
        r = curve.multiply(k, curve.g)[0] % n
        s = pow(k, n - 2, n) * (e + r * d) % n
        if r and s:
            return r, s


class AeadTests(unittest.TestCase):
    def test_chacha20_poly1305_rfc8439(self):
        key = bytes(range(0x80, 0xa0))
        nonce = bytes.fromhex("070000004041424344454647")
        aad = bytes.fromhex("50515253c0c1c2c3c4c5c6c7")
        pt = (b"Ladies and Gentlemen of the class of '99: If I could offer you only one tip for the future, "
              b"sunscreen would be it.")
        out = c.ChaCha20Poly1305(key).encrypt(nonce, pt, aad)
        self.assertEqual(out[-16:].hex(), "1ae10b594f09e26a7e902ecbd0600691")
        self.assertEqual(out[:16].hex(), "d31a8d34648e60db7b86afbc53ef7ec2")
        self.assertEqual(c.ChaCha20Poly1305(key).decrypt(nonce, out, aad), pt)
        with self.assertRaises(ValueError):
            c.ChaCha20Poly1305(key).decrypt(nonce, out[:-1] + b"\x00", aad)

    def test_aes_gcm_nist_vectors(self):
        # GCM spec test case 4 (AES-128, with AAD) and test case 16 (AES-256)
        key = bytes.fromhex("feffe9928665731c6d6a8f9467308308")
        iv = bytes.fromhex("cafebabefacedbaddecaf888")
        pt = bytes.fromhex("d9313225f88406e5a55909c5aff5269a86a7a9531534f7da2e4c303d8a318a721c3c0c95956809532fcf0e2449a6b525b16aedf5aa0de657ba637b39")
        aad = bytes.fromhex("feedfacedeadbeeffeedfacedeadbeefabaddad2")
        out = c.AESGCM(key).encrypt(iv, pt, aad)
        self.assertEqual(out[:-16].hex(), "42831ec2217774244b7221b784d0d49ce3aa212f2c02a4e035c17e2329aca12e21d514b25466931c7d8f6a5aac84aa051ba30b396a0aac973d58e091")
        self.assertEqual(out[-16:].hex(), "5bc94fbc3221a5db94fae95ae7121a47")
        self.assertEqual(c.AESGCM(key).decrypt(iv, out, aad), pt)
        key256 = bytes.fromhex("feffe9928665731c6d6a8f9467308308feffe9928665731c6d6a8f9467308308")
        out = c.AESGCM(key256).encrypt(iv, pt, aad)
        self.assertEqual(out[-16:].hex(), "76fc6ece0f4e1768cddf8853bb2d551b")

    def test_ghash_tables_match_bit_by_bit(self):
        h = int.from_bytes(os.urandom(16), "big")
        g = c._GHash(h)
        for _ in range(20):
            x = int.from_bytes(os.urandom(16), "big")
            self.assertEqual(g.mult(x), c._gf_mult(x, h))


class RsaTests(unittest.TestCase):
    def test_pkcs1_and_pss_round_trip_with_a_test_key(self):
        n, e, d = _rsa_test_key()
        msg = b"certificate body"
        k = (n.bit_length() + 7) // 8
        t = c._DIGEST_INFO["sha256"] + c.sha256(msg)
        em = b"\x00\x01" + b"\xff" * (k - len(t) - 3) + b"\x00" + t
        sig = pow(int.from_bytes(em, "big"), d, n).to_bytes(k, "big")
        self.assertTrue(c.rsa_pkcs1_verify(n, e, c.SHA256, msg, sig))
        self.assertFalse(c.rsa_pkcs1_verify(n, e, c.SHA256, msg + b"!", sig))
        sig = _pss_sign(n, d, c.SHA256, msg)
        self.assertTrue(c.rsa_pss_verify(n, e, c.SHA256, msg, sig))
        self.assertFalse(c.rsa_pss_verify(n, e, c.SHA256, msg + b"!", sig))


def _rsa_test_key():
    # A fresh 2048-bit key from openssl; only the padding code is under test here
    import subprocess
    pem = subprocess.check_output(["openssl", "genpkey", "-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:2048"],
                                  stderr=subprocess.DEVNULL)
    text = subprocess.check_output(["openssl", "pkey", "-noout", "-text"], input=pem).decode()

    def field(name, nxt):
        block = text.split(name + ":")[1].split(nxt + ":")[0]
        return int("".join(block.split()).replace(":", ""), 16)

    n = field("modulus", "publicExponent")
    d = field("privateExponent", "prime1")
    return n, 65537, d


def _pss_sign(n, d, h, msg):
    mod_bits = n.bit_length() - 1
    em_len = (mod_bits + 7) // 8
    salt = os.urandom(h.size)
    m_hash = h(b"\x00" * 8 + h(msg) + salt)
    db = b"\x00" * (em_len - 2 * h.size - 2) + b"\x01" + salt
    masked = bytearray(a ^ b for a, b in zip(db, c._mgf1(h, m_hash, len(db))))
    masked[0] &= 0xFF >> (8 * em_len - mod_bits)
    em = bytes(masked) + m_hash + b"\xbc"
    k = (n.bit_length() + 7) // 8
    return pow(int.from_bytes(em, "big"), d, n).to_bytes(k, "big")


if __name__ == "__main__":
    unittest.main()
