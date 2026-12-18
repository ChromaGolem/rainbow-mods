# A tiny HTTP server for tests/test_relay.sh: records each request, answers 200 with a rate
# limit reply and Retry-After, as the collector does when an install sends too much.
import http.server, sys

port_file, log_file = sys.argv[1], sys.argv[2]

class Handler(http.server.BaseHTTPRequestHandler):
    def do_POST(self):
        body = self.rfile.read(int(self.headers.get("Content-Length", 0))).decode()
        with open(log_file, "a") as f:
            f.write(f"POST {self.path} {body}\n")
        reply = b'{"rate_limited":true,"retry_after":30,"dropped":0}'
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Retry-After", "30")
        self.send_header("Content-Length", str(len(reply)))
        self.end_headers()
        self.wfile.write(reply)

    def log_message(self, *args):
        pass

server = http.server.HTTPServer(("127.0.0.1", 0), Handler)
with open(port_file, "w") as f:
    f.write(str(server.server_address[1]))
server.serve_forever()
