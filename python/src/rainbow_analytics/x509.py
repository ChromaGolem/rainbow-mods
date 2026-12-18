"""X.509 certificate checks for the TLS client: parse DER, build a chain to a trusted root,
verify each signature, and check dates, CA flags and the host name.

Trusted roots are Mozilla's list (certifi's cacert.pem, shipped as cacert.pem in the library).
They are indexed by subject at first use; a root's own key is parsed only when a chain reaches it.

Part of Rainbow Analytics for The Sims 4 (sdk/mods/sims4). MIT License, Chroma Golem Inc.
"""

import binascii
import calendar
import re

from . import crypto

OID_RSA = "1.2.840.113549.1.1.1"
OID_EC = "1.2.840.10045.2.1"
OID_SAN = "2.5.29.17"
OID_BASIC_CONSTRAINTS = "2.5.29.19"
OID_KEY_USAGE = "2.5.29.15"
OID_CN = "2.5.4.3"

SIGNATURES = {
    "1.2.840.113549.1.1.11": ("rsa", crypto.SHA256),
    "1.2.840.113549.1.1.12": ("rsa", crypto.SHA384),
    "1.2.840.113549.1.1.13": ("rsa", crypto.SHA512),
    "1.2.840.10045.4.3.2": ("ecdsa", crypto.SHA256),
    "1.2.840.10045.4.3.3": ("ecdsa", crypto.SHA384),
    "1.2.840.10045.4.3.4": ("ecdsa", crypto.SHA512),
}

MAX_CHAIN = 6


class CertificateError(Exception):
    pass


# ─── DER ───────────────────────────────────────────────────


def read_tlv(data, pos=0):
    """(tag, value start, value end, next position) of the DER element at pos."""
    if pos + 2 > len(data):
        raise CertificateError("truncated DER")
    tag = data[pos]
    length = data[pos + 1]
    pos += 2
    if length & 0x80:
        n = length & 0x7F
        if n == 0 or n > 4 or pos + n > len(data):
            raise CertificateError("bad DER length")
        length = int.from_bytes(data[pos:pos + n], "big")
        pos += n
    end = pos + length
    if end > len(data):
        raise CertificateError("truncated DER")
    return tag, pos, end, end


def children(data, start, end):
    """(tag, value start, value end) of each element between start and end."""
    return [(tag, s, e) for tag, s, e, _ in elements(data, start, end)]


def elements(data, start, end):
    """(tag, value start, value end, element start) of each element: the element's whole DER
    encoding is data[element start:value end]."""
    out = []
    pos = start
    while pos < end:
        first = pos
        tag, s, e, pos = read_tlv(data, pos)
        out.append((tag, s, e, first))
    return out


def decode_oid(raw):
    if not raw:
        raise CertificateError("empty OID")
    first = raw[0]
    parts = [min(first // 40, 2), first - 40 * min(first // 40, 2)]
    value = 0
    for b in raw[1:]:
        value = (value << 7) | (b & 0x7F)
        if not b & 0x80:
            parts.append(value)
            value = 0
    return ".".join(str(p) for p in parts)


def decode_integer(raw):
    return int.from_bytes(raw, "big", signed=True)


def _time(data, tag, s, e):
    text = data[s:e].decode("ascii")
    if tag == 0x17:  # UTCTime YYMMDDHHMMSSZ
        m = re.match(r"^(\d\d)(\d\d)(\d\d)(\d\d)(\d\d)(\d\d)?Z$", text)
        if not m:
            raise CertificateError("bad UTCTime")
        year = int(m.group(1))
        year += 2000 if year < 50 else 1900
        rest = [int(g or 0) for g in m.groups()[1:]]
    elif tag == 0x18:  # GeneralizedTime YYYYMMDDHHMMSSZ
        m = re.match(r"^(\d{4})(\d\d)(\d\d)(\d\d)(\d\d)(\d\d)?(\.\d+)?Z$", text)
        if not m:
            raise CertificateError("bad GeneralizedTime")
        year = int(m.group(1))
        rest = [int(g or 0) for g in m.groups()[1:6]]
    else:
        raise CertificateError("bad time")
    return calendar.timegm((year, rest[0], rest[1], rest[2], rest[3], rest[4], 0, 0, 0))


# ─── Certificates ──────────────────────────────────────────


class Certificate(object):
    def __init__(self, der):
        self.der = bytes(der)
        d = self.der
        tag, s, e, _ = read_tlv(d, 0)
        if tag != 0x30:
            raise CertificateError("not a certificate")
        parts = elements(d, s, e)
        if len(parts) != 3:
            raise CertificateError("bad certificate")
        (t_tag, t_s, t_e, t_start), (a_tag, a_s, a_e, _), (sig_tag, sig_s, sig_e, _) = parts
        self.tbs = d[t_start:t_e]
        self.signature_oid = decode_oid(_first_oid(d, a_s, a_e))
        if sig_tag != 0x03 or d[sig_s] != 0:
            raise CertificateError("bad signature bits")
        self.signature = d[sig_s + 1:sig_e]
        tbs = elements(d, t_s, t_e)
        i = 0
        self.version = 1
        if tbs[0][0] == 0xA0:
            ver = children(d, tbs[0][1], tbs[0][2])
            self.version = decode_integer(d[ver[0][1]:ver[0][2]]) + 1
            i = 1
        self.serial = decode_integer(d[tbs[i][1]:tbs[i][2]])
        issuer = tbs[i + 2]
        validity = tbs[i + 3]
        subject = tbs[i + 4]
        spki = tbs[i + 5]
        self.issuer = d[issuer[3]:issuer[2]]
        self.subject = d[subject[3]:subject[2]]
        times = children(d, validity[1], validity[2])
        self.not_before = _time(d, *times[0])
        self.not_after = _time(d, *times[1])
        self._spki = (spki[1], spki[2])
        self._key = None
        self.is_ca = False
        self.path_len = None
        self.key_usage = None
        self.dns_names = []
        self.ip_addresses = []
        self.common_names = []
        for tag, s2, e2 in children(d, subject[1], subject[2]):
            for _, as_, ae in children(d, s2, e2):
                attr = children(d, as_, ae)
                if len(attr) == 2 and decode_oid(d[attr[0][1]:attr[0][2]]) == OID_CN:
                    self.common_names.append(d[attr[1][1]:attr[1][2]].decode("utf-8", "replace"))
        for tag, s2, e2, _ in tbs[i + 6:]:
            if tag == 0xA3:
                self._read_extensions(children(d, s2, e2)[0])

    def _read_extensions(self, seq):
        d = self.der
        for _, s, e in children(d, seq[1], seq[2]):
            items = children(d, s, e)
            oid = decode_oid(d[items[0][1]:items[0][2]])
            value = items[-1]
            if oid == OID_BASIC_CONSTRAINTS:
                inner = children(d, value[1], value[2])[0]
                for tag, s2, e2 in children(d, inner[1], inner[2]):
                    if tag == 0x01:
                        self.is_ca = d[s2:e2] != b"\x00"
                    elif tag == 0x02:
                        self.path_len = decode_integer(d[s2:e2])
            elif oid == OID_SAN:
                inner = children(d, value[1], value[2])[0]
                for tag, s2, e2 in children(d, inner[1], inner[2]):
                    if tag == 0x82:
                        self.dns_names.append(d[s2:e2].decode("ascii", "replace").lower())
                    elif tag == 0x87:
                        self.ip_addresses.append(bytes(d[s2:e2]))
            elif oid == OID_KEY_USAGE:
                inner = children(d, value[1], value[2])[0]
                bits = d[inner[1]:inner[2]]
                if len(bits) >= 2:
                    self.key_usage = bits[1]

    @property
    def public_key(self):
        """("rsa", n, e) or ("ec", curve, point)."""
        if self._key is None:
            d = self.der
            alg, bits = children(d, *self._spki)
            alg_parts = children(d, alg[1], alg[2])
            oid = decode_oid(d[alg_parts[0][1]:alg_parts[0][2]])
            if d[bits[1]] != 0:
                raise CertificateError("bad key bits")
            raw = d[bits[1] + 1:bits[2]]
            if oid == OID_RSA:
                _, s, e, _ = read_tlv(raw, 0)
                n_part, e_part = children(raw, s, e)[:2]
                self._key = ("rsa", decode_integer(raw[n_part[1]:n_part[2]]), decode_integer(raw[e_part[1]:e_part[2]]))
            elif oid == OID_EC:
                curve_oid = decode_oid(d[alg_parts[1][1]:alg_parts[1][2]])
                curve = crypto.CURVES.get(curve_oid)
                if curve is None:
                    raise CertificateError("unsupported curve " + curve_oid)
                self._key = ("ec", curve, curve.decode_point(raw))
            else:
                raise CertificateError("unsupported key type " + oid)
        return self._key

    def verify_signed_by(self, issuer):
        kind_hash = SIGNATURES.get(self.signature_oid)
        if kind_hash is None:
            return False
        kind, h = kind_hash
        try:
            key = issuer.public_key
        except (CertificateError, ValueError):
            return False
        return verify_signature(key, kind, h, self.tbs, self.signature)


def _first_oid(data, start, end):
    tag, s, e, _ = read_tlv(data, start)
    if tag != 0x06:
        raise CertificateError("expected an OID")
    return data[s:e]


def decode_ecdsa_signature(sig):
    tag, s, e, _ = read_tlv(sig, 0)
    if tag != 0x30:
        raise CertificateError("bad ECDSA signature")
    parts = children(sig, s, e)
    if len(parts) != 2 or parts[0][0] != 0x02 or parts[1][0] != 0x02:
        raise CertificateError("bad ECDSA signature")
    return decode_integer(sig[parts[0][1]:parts[0][2]]), decode_integer(sig[parts[1][1]:parts[1][2]])


def verify_signature(key, kind, h, message, signature, pss=False):
    try:
        if kind == "ecdsa":
            if key[0] != "ec":
                return False
            r, s = decode_ecdsa_signature(signature)
            return key[1].verify(key[2], h(message), r, s)
        if kind == "rsa":
            if key[0] != "rsa":
                return False
            if pss:
                return crypto.rsa_pss_verify(key[1], key[2], h, message, signature)
            return crypto.rsa_pkcs1_verify(key[1], key[2], h, message, signature)
    except (CertificateError, ValueError, IndexError):
        return False
    return False


# ─── Trust store ───────────────────────────────────────────


class TrustStore(object):
    def __init__(self, pem_text):
        self._by_subject = {}
        for block in re.findall(r"-----BEGIN CERTIFICATE-----(.+?)-----END CERTIFICATE-----", pem_text, re.S):
            der = binascii.a2b_base64("".join(block.split()))
            try:
                subject = _subject_of(der)
            except (CertificateError, IndexError, ValueError):
                continue
            self._by_subject.setdefault(subject, []).append(der)
        self._parsed = {}

    def __len__(self):
        return sum(len(v) for v in self._by_subject.values())

    def issuers_of(self, cert):
        out = []
        for der in self._by_subject.get(cert.issuer, ()):
            parsed = self._parsed.get(der)
            if parsed is None:
                try:
                    parsed = Certificate(der)
                except (CertificateError, IndexError, ValueError):
                    continue
                self._parsed[der] = parsed
            out.append(parsed)
        return out

    def contains(self, cert):
        return cert.der in self._by_subject.get(cert.subject, ())


def _subject_of(der):
    _, s, e, _ = read_tlv(der, 0)
    tbs = children(der, s, e)[0]
    items = elements(der, tbs[1], tbs[2])
    i = 1 if items[0][0] == 0xA0 else 0
    subject = items[i + 4]
    return der[subject[3]:subject[2]]


# ─── Chain and host name ───────────────────────────────────


def verify_chain(chain_der, store, host, now):
    """Checks the server's certificates (leaf first) up to a root in store. Returns the leaf."""
    if not chain_der:
        raise CertificateError("the server sent no certificate")
    certs = []
    for der in chain_der[:10]:
        try:
            certs.append(Certificate(der))
        except (IndexError, ValueError) as e:
            raise CertificateError("couldn't read a certificate: %s" % e)
    leaf = certs[0]
    check_host(leaf, host)
    pool = certs[1:]
    if not _build(leaf, pool, store, now, 0, set()):
        raise CertificateError("certificate chain for %s doesn't reach a trusted root" % host)
    return leaf


def _valid_at(cert, now):
    return cert.not_before - 300 <= now <= cert.not_after + 300


def _build(cert, pool, store, now, depth, seen):
    if depth > MAX_CHAIN:
        return False
    if not _valid_at(cert, now):
        raise CertificateError("certificate expired or not yet valid (check the computer's clock)")
    if store.contains(cert):
        return True
    for root in store.issuers_of(cert):
        if _valid_at(root, now) and cert.verify_signed_by(root):
            return True
    for candidate in pool:
        if candidate.subject != cert.issuer or candidate.der in seen:
            continue
        if not candidate.is_ca or (candidate.key_usage is not None and not candidate.key_usage & 0x04):
            continue
        if candidate.path_len is not None and candidate.path_len < depth:
            continue
        if not cert.verify_signed_by(candidate):
            continue
        try:
            if _build(candidate, pool, store, now, depth + 1, seen | {candidate.der}):
                return True
        except CertificateError:
            continue
    return False


def check_host(cert, host):
    host = host.lower().rstrip(".")
    ip = _ip_bytes(host)
    if ip is not None:
        if ip in cert.ip_addresses:
            return
        raise CertificateError("certificate is not for %s" % host)
    # Common names count only for certificates without a subjectAltName (none from public CAs)
    names = cert.dns_names or [n.lower() for n in cert.common_names]
    for name in names:
        if _match(name, host):
            return
    raise CertificateError("certificate is not for %s" % host)


def _match(pattern, host):
    pattern = pattern.rstrip(".")
    if pattern == host:
        return True
    if pattern.startswith("*.") and "*" not in pattern[2:]:
        suffix = pattern[1:]
        return host.endswith(suffix) and "." not in host[:-len(suffix)] and len(host) > len(suffix)
    return False


def _ip_bytes(host):
    if re.match(r"^\d+\.\d+\.\d+\.\d+$", host):
        parts = [int(p) for p in host.split(".")]
        if all(0 <= p <= 255 for p in parts):
            return bytes(parts)
    return None
