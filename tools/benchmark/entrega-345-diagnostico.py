#!/usr/bin/env python3
"""Mede apenas o laboratório identificado pelo rótulo da Entrega 3.4.5."""
import argparse
import concurrent.futures
import hashlib
import hmac
import http.client
import json
import math
from pathlib import Path
import statistics
import subprocess
import socket
import threading
import time
import uuid
from http.cookies import SimpleCookie

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--mode", choices=["diagnose", "bench", "failure", "restart", "auth"], required=True)
parser.add_argument("--variant", default="baseline")
parser.add_argument("--repeat", type=int, default=1)
args = parser.parse_args()
private = json.loads(Path("/private/tmp/sp345-private.json").read_text())
lab = private["lab"]
api, pg = lab + "-api", lab + "-pg"

def run(*command, input=None):
    result = subprocess.run(command, input=input, text=True, capture_output=True)
    if result.returncode:
        raise RuntimeError(f"{command[0]} {command[1]} falhou: {result.stderr[-500:]}")
    return result.stdout.strip()

for container in (api, pg):
    assert run("docker", "inspect", "--format", '{{ index .Config.Labels "servico-palavra.task" }}', container) == "entrega-3.4.5"

def sql(statement):
    return run("docker", "exec", "-i", pg, "psql", "-X", "-qAt", "-v", "ON_ERROR_STOP=1",
               "-U", "sp345lab", "-d", "sp345lab", input=statement)

def emit(record):
    print(json.dumps(record, ensure_ascii=False), flush=True)

class Client:
    def __init__(self, number):
        self.ip = f"192.0.2.{number}"
        self.cookies = SimpleCookie()
        self.csrf = None
    def request(self, path, method="GET", body=None):
        correlation = str(uuid.uuid4())
        fields = ["v1", str(int(time.time())), uuid.uuid4().hex, self.ip]
        signature = hmac.new(bytes.fromhex(private["key"]), "\n".join(fields + [method, path]).encode(), hashlib.sha256).hexdigest()
        headers = {"X-Correlation-ID": correlation, "Accept": "application/json",
                   "X-ServicoPalavra-Client-Identity": "|".join(fields + [signature])}
        if self.cookies:
            headers["Cookie"] = "; ".join(f"{k}={v.value}" for k, v in self.cookies.items())
        if self.csrf:
            headers["X-CSRF-TOKEN"] = self.csrf
        if body is not None:
            headers["Content-Type"] = "application/json"
        connection = http.client.HTTPConnection("127.0.0.1", private["apiport"], timeout=120)
        start = time.perf_counter()
        try:
            connection.request(method, path, json.dumps(body) if body is not None else None, headers)
            response = connection.getresponse()
            payload = response.read()
            for key, value in response.getheaders():
                if key.lower() == "set-cookie":
                    self.cookies.load(value)
            return response.status, payload, (time.perf_counter() - start) * 1000, correlation
        finally:
            connection.close()
    def ok(self, path, method="GET", body=None):
        status, payload, _, _ = self.request(path, method, body)
        if status != 200:
            raise RuntimeError(f"HTTP {status} em {path}")
        return json.loads(payload)["data"]

clients = [Client(i + 10) for i in range(12)]
first = clients[0]
first.csrf = first.ok("/api/auth/csrf")["token"]
first.ok("/api/auth/login", "POST", {"email": "sp345-admin@example.invalid", "senha": private["password"]})
if args.mode == "bench":
    for i, client in enumerate(clients[1:], 1):
        client.csrf = client.ok("/api/auth/csrf")["token"]
        client.ok("/api/auth/login", "POST", {
            "email": f"sp345-load-{i}@example.invalid", "senha": private["password"]})
user = sql("""SELECT "Id" FROM "Usuarios" WHERE "Email"='sp345-admin@example.invalid'""")
active = sql(f"""SELECT "Id" FROM "PlanosBiblicosUsuario" WHERE "UsuarioId"='{user}' AND "Ativo" """)
for i, client in enumerate(clients):
    client.plan = active if i == 0 else sql(f"""SELECT p."Id" FROM "PlanosBiblicosUsuario" p
        JOIN "Usuarios" u ON u."Id"=p."UsuarioId"
        WHERE u."Email"='sp345-load-{i}@example.invalid' AND p."Ativo" """)
historical = sql(f"""SELECT "Id" FROM "PlanosBiblicosUsuario" WHERE "UsuarioId"='{user}' AND NOT "Ativo" LIMIT 1""")
routes = {
    "dashboard": "/api/dashboard/me", "active": "/api/planos-biblicos/me/ativo",
    "history": "/api/planos-biblicos/me/historico",
    "days": f"/api/planos-biblicos/{active}/dias",
    "historical_days": f"/api/planos-biblicos/{historical}/dias",
    "delays": f"/api/planos-biblicos/{active}/calendario/atrasos",
    "simulation": f"/api/planos-biblicos/{active}/calendario/simulacao",
    "contents": "/api/conteudos?pagina=1&tamanhoPagina=25",
    "deep": "/api/conteudos?pagina=800&tamanhoPagina=25",
    "rare": "/api/conteudos?busca=Raro&pagina=1&tamanhoPagina=25",
    "broad": "/api/conteudos?busca=Formacao&pagina=800&tamanhoPagina=25",
    "favorites": "/api/favoritos",
}

if args.mode == "diagnose":
    for name, path in routes.items():
        sql("SELECT pg_stat_statements_reset()")
        status, body, elapsed, correlation = first.request(path)
        time.sleep(.1)
        logs = run("docker", "logs", api)
        events = []
        for line in logs.splitlines():
            try:
                event = json.loads(line)
                if event.get("EventId") == 3301 and event.get("State", {}).get("CorrelationId") == correlation:
                    events.append(event["State"])
            except (ValueError, AttributeError):
                pass
        statements = json.loads(sql("""SELECT coalesce(json_agg(x),'[]') FROM (
            SELECT query, calls, total_exec_time, rows FROM pg_stat_statements
            WHERE dbid=(SELECT oid FROM pg_database WHERE datname=current_database())
            AND query NOT ILIKE '%pg_stat_statements%' ORDER BY total_exec_time DESC) x"""))
        emit({"stage": "diagnostic", "variant": args.variant, "route": name, "status": status,
              "http_bytes": len(body), "elapsed_ms": elapsed, "ef": events[0] if events else None,
              "statements": statements})
    raise SystemExit()

def cgroup():
    output = run("docker", "exec", api, "sh", "-c",
        "cat /sys/fs/cgroup/cpu.stat /sys/fs/cgroup/memory.current /sys/fs/cgroup/memory.peak "
        "/sys/class/net/eth0/statistics/rx_bytes /sys/class/net/eth0/statistics/tx_bytes").splitlines()
    values = dict(line.split() for line in output[:-4])
    return {"cpu_us": int(values["usage_usec"]), "memory": int(output[-4]), "peak": int(output[-3]),
            "rx": int(output[-2]), "tx": int(output[-1])}

def runtime():
    with socket.create_connection(("127.0.0.1", private["metricsport"]), timeout=5) as conn:
        with conn.makefile("rb") as stream:
            return json.loads(stream.readline())

def physical():
    return json.loads(sql("""SELECT coalesce(json_agg(pid),'[]') FROM pg_stat_activity
        WHERE application_name='sp345-api'"""))

if args.mode == "auth":
    other = clients[1]
    other.csrf = other.ok("/api/auth/csrf")["token"]
    other.ok("/api/auth/login", "POST", {"email": "sp345-load-1@example.invalid", "senha": private["password"]})
    cross_status, cross_body, _, _ = other.request(f"/api/planos-biblicos/{active}/dias")
    cross_days = json.loads(cross_body)["data"] if cross_status == 200 else None
    detail_status = other.request(f"/api/planos-biblicos/{active}")[0]
    sql(f"""UPDATE "Usuarios" SET "SecurityStamp"=gen_random_uuid()::text WHERE "Id"='{user}'""")
    revoked_status = first.request(routes["dashboard"])[0]
    emit({"stage": "auth", "cross_days_status": cross_status, "cross_days_empty": cross_days == [],
          "cross_detail_status": detail_status, "revoked_status": revoked_status})
    if cross_status != 200 or cross_days != [] or detail_status != 404 or revoked_status != 401:
        raise RuntimeError("Falha na verificação de isolamento ou revogação.")
    raise SystemExit()

if args.mode == "failure":
    first.ok(routes["dashboard"])
    before = runtime()
    killed = int(sql("""SELECT count(*) FROM
        (SELECT pg_terminate_backend(pid) FROM pg_stat_activity
         WHERE application_name='sp345-api' AND pid <> pg_backend_pid()) terminated"""))
    for attempt in range(15):
        start = runtime()
        status, body, elapsed, _ = first.request(routes["dashboard"])
        end = runtime()
        emit({"stage": "failure_recovery", "attempt": attempt + 1, "terminated": killed if attempt == 0 else 0,
              "status": status, "ms": elapsed, "commands": end["commands"] - start["commands"],
              "opens": end["opens"] - start["opens"]})
        if status == 200:
            break
    else:
        raise RuntimeError("A sessão não recuperou no limite do ensaio.")
    raise SystemExit()

if args.mode == "restart":
    first.ok(routes["dashboard"])
    start = time.perf_counter()
    run("docker", "restart", api)
    private["apiport"] = int(run("docker", "port", api, "8080/tcp").rsplit(":", 1)[1])
    private["metricsport"] = int(run("docker", "port", api, "9099/tcp").rsplit(":", 1)[1])
    Path("/private/tmp/sp345-private.json").write_text(json.dumps(private))
    for _ in range(240):
        try:
            if first.request("/health")[0] == 200:
                break
        except (OSError, http.client.HTTPException):
            pass
        time.sleep(.5)
    else:
        raise RuntimeError("API não recuperou após reinício.")
    ready_ms = (time.perf_counter() - start) * 1000
    cold = first.request(routes["dashboard"])
    warm = first.request(routes["dashboard"])
    emit({"stage": "restart", "ready_ms": ready_ms, "first_ms": cold[2], "warm_ms": warm[2],
          "first_status": cold[0], "warm_status": warm[0]})
    raise SystemExit()

def workload(path, profile):
    def send_request(client):
        return client.request(path.replace(active, client.plan))
    if profile == "paced":
        result = []
        for client in clients[:8]:
            result.append(send_request(client))
            time.sleep(.175)
        return result
    width = int(profile)
    result = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=width) as executor:
        for offset in range(0, 12, width):
            group = clients[offset:offset + width]
            barrier = threading.Barrier(len(group))
            def send(client):
                barrier.wait()
                return send_request(client)
            result.extend(f.result() for f in [executor.submit(send, c) for c in group])
    return result

for name in ("dashboard", "active", "history", "delays", "simulation", "contents", "deep", "rare", "broad", "favorites"):
    path = routes[name]
    profiles = ("1", "4", "12", "paced") if name in ("dashboard", "contents", "rare") else ("1", "4")
    for profile in profiles:
        first.ok(path)  # aquecimento fora da janela
        sql("SELECT pg_stat_statements_reset()")
        before = cgroup()
        runtime_before = runtime()
        physical_before = physical()
        start_ms = time.time() * 1000
        start = time.perf_counter()
        results = workload(path, profile)
        wall = time.perf_counter() - start
        end_ms = time.time() * 1000
        after = cgroup()
        runtime_after = runtime()
        physical_after = physical()
        stats = json.loads(sql("""SELECT coalesce(json_agg(x),'[]') FROM (
          SELECT CASE WHEN query='DISCARD ALL' THEN 'reset' ELSE 'command' END kind,
          sum(calls)::bigint calls, sum(total_exec_time) ms FROM pg_stat_statements
          WHERE dbid=(SELECT oid FROM pg_database WHERE datname=current_database())
          AND query NOT ILIKE '%pg_stat_statements%' GROUP BY 1) x"""))
        runtime_delta = {k: runtime_after[k] - runtime_before[k] for k in
                         ("cpu_ms", "allocated", "gen0", "gen1", "gen2", "commands", "opens", "sql_ms", "open_ms")}
        times = sorted(r[2] for r in results)
        statuses = {}
        for status, *_ in results:
            statuses[str(status)] = statuses.get(str(status), 0) + 1
        emit({"stage": "measure", "variant": args.variant, "repeat": args.repeat, "route": name,
              "profile": profile, "n": len(times), "p50_ms": statistics.median(times),
              "p95_ms": times[math.ceil(len(times) * .95) - 1], "max_ms": max(times),
              "rps": len(times) / wall, "statuses": statuses, "http_bytes": sum(len(r[1]) for r in results),
              "cgroup_delta": {k: after[k] - before[k] for k in ("cpu_us", "rx", "tx")},
              "memory_after": after["memory"], "memory_peak": after["peak"],
              "runtime_delta": runtime_delta, "threads_before": runtime_before["threads"],
              "threads_after": runtime_after["threads"], "pending_after": runtime_after["pending"],
              "physical_pids_observed": len(set(physical_before + physical_after)), "pg": stats})
