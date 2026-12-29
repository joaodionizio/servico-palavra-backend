#!/usr/bin/env python3
"""Conta mensagens PostgreSQL sem registrar payload no laboratório local."""
import collections
import json
from pathlib import Path
import select
import socket
import socketserver
import struct
import subprocess
import threading

private = json.loads(Path("/private/tmp/sp345-private.json").read_text())
pg = private["lab"] + "-pg"
label = subprocess.check_output(["docker", "inspect", "--format",
    '{{ index .Config.Labels "servico-palavra.task" }}', pg], text=True).strip()
assert label == "entrega-3.4.5"
counts = collections.Counter()
lock = threading.Lock()

def count(key, n=1):
    with lock:
        counts[key] += n

class Decoder:
    def __init__(self, frontend):
        self.buffer = bytearray()
        self.startup = frontend
        self.frontend = frontend
    def feed(self, data):
        self.buffer.extend(data)
        if self.startup:
            if len(self.buffer) < 4:
                return
            length = struct.unpack("!I", self.buffer[:4])[0]
            if len(self.buffer) < length:
                return
            del self.buffer[:length]
            self.startup = False
        while len(self.buffer) >= 5:
            length = struct.unpack("!I", self.buffer[1:5])[0] + 1
            if length < 5 or length > 100_000_000:
                raise ValueError("Invalid PostgreSQL frame")
            if len(self.buffer) < length:
                return
            tag = chr(self.buffer[0])
            count(("frontend_" if self.frontend else "backend_") + tag)
            if self.frontend and tag == "Q" and self.buffer[5:length].rstrip(b"\0").strip() == b"DISCARD ALL":
                count("discard_all")
            del self.buffer[:length]

class Handler(socketserver.BaseRequestHandler):
    def handle(self):
        count("physical_connections")
        with socket.create_connection(("127.0.0.1", private["pgport"])) as upstream:
            decoders = {self.request: Decoder(True), upstream: Decoder(False)}
            while True:
                ready, _, _ = select.select(list(decoders), [], [], 30)
                if not ready:
                    return
                for source in ready:
                    data = source.recv(65536)
                    if not data:
                        return
                    count("client_bytes" if source is self.request else "server_bytes", len(data))
                    decoders[source].feed(data)
                    (upstream if source is self.request else self.request).sendall(data)

class Server(socketserver.ThreadingTCPServer):
    daemon_threads = True
    allow_reuse_address = True

root = Path(__file__).resolve().parent
with Server(("127.0.0.1", 0), Handler) as server:
    threading.Thread(target=server.serve_forever, daemon=True).start()
    result = subprocess.run(["dotnet", str(root / "entrega-345-pool/bin/Release/net10.0/Pool.dll"),
        str(server.server_address[1])], text=True, capture_output=True)
    server.shutdown()
    if result.returncode:
        raise RuntimeError(result.stderr)
    for line in result.stdout.splitlines():
        print(line)
    print(json.dumps({"stage": "wire", "counts": dict(counts)}))
