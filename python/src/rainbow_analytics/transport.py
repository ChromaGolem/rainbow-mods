"""HTTP/1.1 POST for the sender thread: plain sockets for http://, the bundled TLS 1.3 client for
https:// (the game's Python has no ssl module). One connection is kept open between batches and
reopened when the server closes it.

Part of Rainbow Analytics for The Sims 4 (sdk: python/ in ChromaGolem/rainbow-mods). MIT License.
"""

import pkgutil
import socket
import time

from . import tls, x509

USER_AGENT = "RainbowAnalytics-Sims4"
TIMEOUT = 20.0

_store = []


def trust_store():
    if not _store:
        pem = pkgutil.get_data(__package__, "cacert.pem")
        _store.append(x509.TrustStore(pem.decode("ascii", "replace")))
    return _store[0]


def _split(url):
    scheme, _, rest = url.partition("://")
    if scheme not in ("http", "https") or not rest:
        raise ValueError("unsupported URL " + url)
    hostport, slash, path = rest.partition("/")
    host, colon, port = hostport.rpartition(":")
    if not colon or not port.isdigit():
        host, port = hostport, ("443" if scheme == "https" else "80")
    return scheme, host, int(port), "/" + path


class _Plain(object):
    def __init__(self, sock):
        self.sock = sock

    def sendall(self, data):
        self.sock.sendall(data)

    def recv(self, n=65536):
        return self.sock.recv(n)

    def close(self):
        try:
            self.sock.close()
        except Exception:
            pass


class Transport(object):
    def __init__(self, user_agent=USER_AGENT, timeout=TIMEOUT, now=time.time):
        self.user_agent = user_agent
        self.timeout = timeout
        self.now = now
        self._conn = None
        self._conn_key = None
        self._used_at = 0

    def _connect(self, scheme, host, port):
        sock = socket.create_connection((host, port), timeout=self.timeout)
        if scheme == "http":
            return _Plain(sock)
        return tls.connect(host, port, trust_store(), timeout=self.timeout, sock=sock)

    def close(self):
        if self._conn is not None:
            self._conn.close()
        self._conn = None

    def post(self, url, body, content_type="application/json"):
        """(status, body text, headers dict with lowercase names)."""
        scheme, host, port, path = _split(url)
        key = (scheme, host, port)
        # Reuse a connection that's less than 50 s idle (servers close idle ones around 60 s)
        reuse = self._conn is not None and self._conn_key == key and self.now() - self._used_at < 50
        if not reuse:
            self.close()
        for attempt in (0, 1):
            if self._conn is None:
                self._conn = self._connect(scheme, host, port)
                self._conn_key = key
                fresh = True
            else:
                fresh = False
            try:
                result = self._exchange(host, port, scheme, path, body, content_type)
                self._used_at = self.now()
                return result
            except (OSError, EOFError, tls.TLSError, ConnectionError):
                self.close()
                if fresh or attempt:
                    raise
                # the kept connection had gone stale: try once more on a new one
        raise ConnectionError("unreachable")

    def _exchange(self, host, port, scheme, path, body, content_type):
        default_port = 443 if scheme == "https" else 80
        host_header = host if port == default_port else "%s:%d" % (host, port)
        head = ("POST %s HTTP/1.1\r\nHost: %s\r\nUser-Agent: %s\r\nContent-Type: %s\r\n"
                "Content-Length: %d\r\nConnection: keep-alive\r\n\r\n"
                % (path, host_header, self.user_agent, content_type, len(body)))
        self._conn.sendall(head.encode("ascii") + body)
        return self._read_response()

    def _read_response(self):
        buf = b""
        while b"\r\n\r\n" not in buf:
            chunk = self._conn.recv(65536)
            if not chunk:
                raise ConnectionError("connection closed before the response")
            buf += chunk
            if len(buf) > 65536:
                raise ConnectionError("response headers too long")
        head, _, rest = buf.partition(b"\r\n\r\n")
        lines = head.decode("latin-1").split("\r\n")
        parts = lines[0].split(" ", 2)
        if len(parts) < 2 or not parts[0].startswith("HTTP/"):
            raise ConnectionError("not an HTTP response")
        status = int(parts[1])
        headers = {}
        for line in lines[1:]:
            name, _, value = line.partition(":")
            headers[name.strip().lower()] = value.strip()
        if headers.get("transfer-encoding", "").lower() == "chunked":
            body, rest = self._read_chunked(rest)
        else:
            length = int(headers.get("content-length", "0") or 0)
            while len(rest) < length:
                chunk = self._conn.recv(65536)
                if not chunk:
                    raise ConnectionError("connection closed mid-response")
                rest += chunk
            body = rest[:length]
        if headers.get("connection", "").lower() == "close":
            self.close()
        return status, body.decode("utf-8", "replace"), headers

    def _read_chunked(self, rest):
        body = b""
        while True:
            while b"\r\n" not in rest:
                chunk = self._conn.recv(65536)
                if not chunk:
                    raise ConnectionError("connection closed mid-chunk")
                rest += chunk
            size_line, _, rest = rest.partition(b"\r\n")
            size = int(size_line.split(b";")[0].strip() or b"0", 16)
            while len(rest) < size + 2:
                chunk = self._conn.recv(65536)
                if not chunk:
                    raise ConnectionError("connection closed mid-chunk")
                rest += chunk
            if size == 0:
                # skip trailers up to the blank line
                while not rest.startswith(b"\r\n") and b"\r\n\r\n" not in rest:
                    chunk = self._conn.recv(65536)
                    if not chunk:
                        break
                    rest += chunk
                return body, b""
            body += rest[:size]
            rest = rest[size + 2:]
