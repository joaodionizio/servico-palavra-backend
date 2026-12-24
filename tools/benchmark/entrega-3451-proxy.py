#!/usr/bin/env python3
"""Proxy TCP descartável para o ensaio do incidente público da 3.4.4."""
import os
import select
import socket
import socketserver
import threading
import time

class Handler(socketserver.BaseRequestHandler):
    def handle(self):
        try:
            with socket.create_connection(("db", 5432), timeout=10) as upstream:
                upstream.settimeout(None)
                if os.path.exists("/probe/tuned"):
                    upstream.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
                    self.request.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
                while True:
                    ready, _, _ = select.select((self.request, upstream), [], [], 1)
                    for source in ready:
                        data = source.recv(65536)
                        if not data:
                            return
                        (upstream if source is self.request else self.request).sendall(data)
        except (OSError, ValueError):
            return

class Server(socketserver.ThreadingTCPServer):
    allow_reuse_address = True
    daemon_threads = True
    request_queue_size = 5

with Server(("0.0.0.0", 5432), Handler) as server:
    def tune():
        while not os.path.exists("/probe/tuned"):
            time.sleep(.1)
        server.socket.listen(128)
    threading.Thread(target=tune, daemon=True).start()
    server.serve_forever()
