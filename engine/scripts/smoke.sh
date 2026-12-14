#!/bin/bash
# Starts the built mindwheel-engine on a throwaway knowledge base and data folder, checks it answers a desktop client
# (hello → app.structure → entries.list), then keeps it running for a client to test against (Ctrl-C stops it).
#   scripts/smoke.sh            build, start, probe, keep running
#   scripts/smoke.sh --once     build, start, probe, stop
# Prints the engine.json path; a C# client reads port and token from it (or set MINDWHEEL_DATA to the data folder).
set -euo pipefail
cd "$(dirname "$0")/.."
once=false
[[ "${1:-}" == "--once" ]] && once=true

swift build --product mindwheel-engine >/dev/null
bin="$(swift build --product mindwheel-engine --show-bin-path)/mindwheel-engine"

tmp="$(mktemp -d -t mindwheel-smoke)"
kb="$tmp/kb"
data="$tmp/data"
mkdir -p "$kb/projects/demo/facts" "$kb/projects/demo/decisions" "$data"
cat > "$kb/kb.json" <<'JSON'
{"version": 1, "projects": [{"id": "demo", "title": "Demo", "paths": []}]}
JSON
printf -- '---\ntitle: The engine runs on Windows\n---\nIt is a Swift process the WinUI shell talks to.\n' > "$kb/projects/demo/facts/engine.md"
printf -- '---\ntitle: Use a loopback WebSocket\ndate: 2026-11-23\n---\nThe shell and the engine talk over 127.0.0.1.\n' \
  > "$kb/projects/demo/decisions/2026-11-23-loopback.md"

"$bin" --kb "$kb" --data "$data" --stay &
pid=$!
cleanup() { kill "$pid" 2>/dev/null || true; wait "$pid" 2>/dev/null || true; rm -rf "$tmp"; }
trap cleanup EXIT

for _ in $(seq 1 100); do [[ -f "$data/engine.json" ]] && break; sleep 0.1; done
[[ -f "$data/engine.json" ]] || { echo "engine.json never appeared" >&2; exit 1; }
echo "engine.json: $data/engine.json"
cat "$data/engine.json"; echo

python3 -I - "$data/engine.json" <<'PY'
import base64, json, os, socket, struct, sys
cfg = json.load(open(sys.argv[1]))
s = socket.create_connection(("127.0.0.1", cfg["port"]), timeout=10)
key = base64.b64encode(os.urandom(16)).decode()
s.sendall(f"GET / HTTP/1.1\r\nHost: 127.0.0.1\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: {key}\r\nSec-WebSocket-Version: 13\r\n\r\n".encode())
buf = b""
while b"\r\n\r\n" not in buf: buf += s.recv(4096)
head, buf = buf.split(b"\r\n\r\n", 1)
assert b" 101 " in head.split(b"\r\n")[0], head
def send(obj):
    data = json.dumps(obj).encode(); mask = os.urandom(4)
    n = len(data)
    hdr = bytes([0x81]) + (bytes([0x80 | n]) if n < 126 else bytes([0x80 | 126]) + struct.pack(">H", n) if n < 65536 else bytes([0x80 | 127]) + struct.pack(">Q", n))
    s.sendall(hdr + mask + bytes(b ^ mask[i % 4] for i, b in enumerate(data)))
def recv():
    global buf
    while True:
        while len(buf) < 2: buf += s.recv(65536)
        op, n = buf[0] & 0x0F, buf[1] & 0x7F; off = 2
        if n == 126: n = struct.unpack(">H", buf[2:4])[0]; off = 4
        elif n == 127: n = struct.unpack(">Q", buf[2:10])[0]; off = 10
        while len(buf) < off + n: buf += s.recv(65536)
        payload, buf = buf[off:off + n], buf[off + n:]
        if op == 1: return json.loads(payload)
def call(i, method, params):
    send({"id": str(i), "method": method, "params": params})
    while True:
        m = recv()
        if m.get("id") == str(i):
            if "error" in m: raise SystemExit(f"{method} failed: {m['error']}")
            return m["result"]
hello = call(1, "hello", {"token": cfg["token"], "client": "desktop", "platform": "windows"})
assert hello.get("desktop") is True, hello
structure = call(2, "app.structure", {"scope": "demo"})
entries = call(3, "entries.list", {"scope": "demo", "section": "facts"})
print("hello:", hello["name"], "scopes:", [x["id"] for x in hello["scopes"]], "services:", len(hello["services"]))
print("app.structure plan rows:", [r["id"] for r in structure["modes"][0]["sections"]][:6], "…")
print("entries.list facts:", [e["title"] for e in entries["entries"]])
sessions = call(4, "sessions.list", {})
factory = call(5, "factory.config.get", {})
state = call(6, "desktop.state", {})
assert "sessions" in sessions and factory["name"] and "factories" in state, (sessions, factory, state)
print("sessions.list:", len(sessions["sessions"]), "factory.config.get:", factory["name"], "factories:", len(state["factories"]))
PY
echo "smoke: ok"
if ! $once; then
  echo "Engine running (pid $pid) on the temp knowledge base $kb. Ctrl-C stops it."
  wait "$pid"
fi
