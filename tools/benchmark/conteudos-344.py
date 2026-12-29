#!/usr/bin/env python3
"""Compara a listagem de conteúdos em APIs locais e PostgreSQL descartável."""
import argparse
import concurrent.futures
import hashlib
import hmac
import http.client
import json
import math
import os
from pathlib import Path
import re
import secrets
import select
import socket
import socketserver
import statistics
import subprocess
import tempfile
import threading
import time
import uuid
from http.cookies import SimpleCookie

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--before", required=True, type=Path)
parser.add_argument("--after", type=Path)
parser.add_argument("--pg-port", required=True, type=int)
parser.add_argument("--psql", default="/opt/homebrew/opt/libpq/bin/psql")
parser.add_argument("--sizes", nargs="+", type=int, default=[100, 3000, 30000])
parser.add_argument("--repetitions", type=int, default=4)
parser.add_argument("--diagnostics-only", action="store_true")
parser.add_argument("--explain-existing", action="store_true", help="Analisa somente a massa já criada em sp344bench.")
parser.add_argument("--verify-ties", action="store_true", help="Verifica empates na massa sintética existente.")
args = parser.parse_args()
if (not 1 <= args.repetitions <= 6 or any(n < 100 or n > 30000 for n in args.sizes)
        or (not args.diagnostics_only and args.after is None)):
    parser.error("Informe candidata para comparar e use tamanhos de 100 a 30000.")

key = secrets.token_hex(32)
password = "A9!" + secrets.token_hex(20)
root = Path(__file__).resolve().parent
process = None
log = None
proxy = None
home = None


def emit(record):
    print(json.dumps(record, ensure_ascii=False), flush=True)


def sql(statement, variables=()):
    command = [args.psql, "-X", "-qAt", "-v", "ON_ERROR_STOP=1", "-h", "127.0.0.1",
               "-p", str(args.pg_port), "-U", "sp344lab", "-d", "sp344bench"]
    for name, value in variables:
        command.extend(["-v", f"{name}={value}"])
    result = subprocess.run(command, input=statement, text=True, capture_output=True)
    if result.returncode:
        raise RuntimeError("Falha no PostgreSQL descartável: " + result.stderr[-800:])
    return result.stdout.strip()


class ProxyHandler(socketserver.BaseRequestHandler):
    def handle(self):
        try:
            with socket.create_connection(("127.0.0.1", args.pg_port), timeout=10) as upstream:
                upstream.settimeout(None)
                upstream.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
                self.request.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
                sockets = (self.request, upstream)
                while True:
                    ready, _, _ = select.select(sockets, [], [], 1)
                    for source in ready:
                        data = source.recv(65536)
                        if not data:
                            return
                        target = upstream if source is self.request else self.request
                        with self.server.lock:
                            self.server.counts[0 if source is self.request else 1] += len(data)
                        target.sendall(data)
        except (OSError, ValueError):
            return


class Proxy(socketserver.ThreadingTCPServer):
    daemon_threads = True
    allow_reuse_address = True
    request_queue_size = 128

    def __init__(self):
        self.lock = threading.Lock()
        self.counts = [0, 0]
        super().__init__(("127.0.0.1", 0), ProxyHandler)

    def snapshot(self):
        with self.lock:
            return tuple(self.counts)


class Client:
    def __init__(self, ip):
        self.ip, self.port = ip, 0
        self.cookies = SimpleCookie()
        self.csrf = None

    def request(self, path, method="GET", body=None):
        correlation = str(uuid.uuid4())
        fields = ["v1", str(int(time.time())), uuid.uuid4().hex, self.ip]
        signature = hmac.new(bytes.fromhex(key), "\n".join(fields + [method, path]).encode(), hashlib.sha256).hexdigest()
        headers = {"X-Correlation-ID": correlation, "Accept": "application/json",
                   "X-ServicoPalavra-Client-Identity": "|".join(fields + [signature])}
        if self.cookies:
            headers["Cookie"] = "; ".join(f"{k}={v.value}" for k, v in self.cookies.items())
        if self.csrf:
            headers["X-CSRF-TOKEN"] = self.csrf
        if body is not None:
            headers["Content-Type"] = "application/json"
        connection = http.client.HTTPConnection("127.0.0.1", self.port, timeout=60)
        start = time.perf_counter()
        try:
            connection.request(method, path, json.dumps(body) if body is not None else None, headers)
            response = connection.getresponse()
            payload = response.read()
            elapsed = (time.perf_counter() - start) * 1000
            for name, value in response.getheaders():
                if name.lower() == "set-cookie":
                    self.cookies.load(value)
            return response.status, payload, elapsed, correlation
        finally:
            connection.close()

    def ok(self, path, method="GET", body=None):
        status, payload, _, _ = self.request(path, method, body)
        if status != 200:
            raise RuntimeError(f"HTTP {status} em {method} {path}")
        return json.loads(payload)["data"]

    def authenticate(self, index, admin=False):
        self.csrf = self.ok("/api/auth/csrf")["token"]
        if admin:
            self.ok("/api/auth/login", "POST", {"email": "sp344-admin@example.invalid", "senha": password})
        else:
            self.ok("/api/auth/register", "POST", {"nome": "Synthetic member",
                    "email": f"sp344-user-{index}@example.invalid", "senha": password})


def stop():
    global process, log
    if process is not None:
        process.terminate()
        try:
            process.wait(timeout=15)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()
        process = None
    if log is not None:
        log.close()
        log = None


def launch(directory, diagnostic=False):
    global process, log
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    env = {k: os.environ[k] for k in ("PATH", "DOTNET_ROOT", "LANG", "TMPDIR") if k in os.environ}
    env.update({"HOME": home.name, "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
                "ASPNETCORE_ENVIRONMENT": "Development", "ASPNETCORE_URLS": f"http://127.0.0.1:{port}",
                "DATABASE_PROVIDER": "postgresql", "Maintenance__Mode": "open", "RENDER": "true",
                "ConnectionStrings__DefaultConnection": f"Host=127.0.0.1;Port={proxy.server_address[1]};Database=sp344bench;Username=sp344lab;SSL Mode=Disable",
                "TrustedClientIdentity__Mode": "required", "TRUSTED_CLIENT_IDENTITY_KEY": key,
                "Email__PasswordReset__Enabled": "false", "Email__PasswordReset__Queue__HmacKey": secrets.token_hex(32),
                "INITIAL_ADMIN_EMAIL": "sp344-admin@example.invalid", "INITIAL_ADMIN_PASSWORD": password,
                "INITIAL_ADMIN_NAME": "Synthetic administrator",
                "Observability__SlowRequestThresholdMs": "1" if diagnostic else "1000"})
    log = tempfile.TemporaryFile(mode="w+b")
    process = subprocess.Popen(["dotnet", str(directory.resolve() / "ServicoPalavra.Api.dll")],
                               cwd=directory, env=env, stdout=log, stderr=log)
    client = Client("192.0.2.1")
    client.port = port
    for _ in range(240):
        if process.poll() is not None:
            raise RuntimeError(f"API encerrou antes da readiness, código {process.returncode}.")
        try:
            if client.request("/health")[0] == 200:
                return port
        except (OSError, http.client.HTTPException):
            pass
        time.sleep(0.25)
    raise RuntimeError("Timeout de readiness.")


def routes(size):
    deep = max(1, int(size * 0.8 / 25) - 1)
    return {
        "first": "/api/conteudos?pagina=1&tamanhoPagina=25",
        "deep": f"/api/conteudos?pagina={deep}&tamanhoPagina=25",
        "category": "/api/conteudos?categoriaSlug=cat-2&tipo=Audio&pagina=1&tamanhoPagina=25",
        "broad": f"/api/conteudos?busca=Formacao&pagina={deep}&tamanhoPagina=25",
        "rare": "/api/conteudos?busca=Raro&pagina=1&tamanhoPagina=25",
        "inactive": "/api/conteudos?categoriaSlug=cat-5&pagina=1&tamanhoPagina=25",
        "admin": "/api/admin/conteudos?pagina=1&tamanhoPagina=25",
        "admin_deep": f"/api/admin/conteudos?pagina={max(1, size // 25 - 1)}&tamanhoPagina=25",
        "unpublished": "/api/admin/conteudos?publicado=false&categoriaSlug=cat-5",
        "slug": "/api/conteudos/sp344-item-000001",
        "id": "/api/conteudos/" + str(uuid.UUID(hashlib.md5(b"sp344-content-1").hexdigest())),
    }


def pg_stats():
    return json.loads(sql("""SELECT coalesce(json_agg(x),'[]') FROM (
        SELECT CASE WHEN query = 'DISCARD ALL' THEN 'reset' ELSE 'command' END AS kind,
        sum(calls)::bigint AS calls, round(sum(total_exec_time)::numeric,3) AS ms
        FROM pg_stat_statements WHERE dbid=(SELECT oid FROM pg_database WHERE datname=current_database())
        AND query NOT ILIKE '%pg_stat_statements%' GROUP BY 1) x"""))


def resources():
    output = subprocess.check_output(["ps", "-p", str(process.pid), "-o", "time=", "-o", "rss="], text=True)
    cpu, rss = output.split()
    seconds = 0
    for part in cpu.split(":"):
        seconds = seconds * 60 + float(part)
    return seconds, int(rss) * 1024


def diagnose(client, name, path, version, size):
    sql("SELECT pg_stat_statements_reset()")
    status, body, _, correlation = client.request(path)
    if status != 200:
        raise RuntimeError(f"Diagnóstico {name}: HTTP {status}.")
    time.sleep(0.05)
    log.seek(0)
    events = []
    for line in log.read().splitlines():
        try:
            entry = json.loads(line)
            if entry.get("EventId") == 3301 and entry.get("State", {}).get("CorrelationId") == correlation:
                events.append(entry["State"])
        except (ValueError, AttributeError):
            pass
    if len(events) != 1:
        raise RuntimeError(f"Evento 3301 ausente em {name}.")
    event = events[0]
    emit({"stage": "diagnostic", "version": version, "size": size, "route": name,
          "ef_commands": event["SqlCommands"], "logical_opens": event["ConnectionOpens"],
          "ef_sql_ms": event["SqlMs"], "http_bytes": len(body), "pg": pg_stats()})
    if size == max(args.sizes) and name in ("first", "deep", "broad", "rare"):
        explain(name, version, size)


def explain(name, version, size):
    statements = json.loads(sql("""SELECT coalesce(json_agg(query),'[]') FROM pg_stat_statements
        WHERE query LIKE 'SELECT%' AND query LIKE '%FROM "Conteudos" AS%'
        AND query NOT ILIKE '%pg_stat_statements%'"""))
    for statement in statements:
        types = json.loads(sql("PREPARE sp344 AS " + statement +
            "; SELECT coalesce(json_agg(t::text ORDER BY ord),'[]') FROM pg_prepared_statements,"
            " LATERAL unnest(parameter_types) WITH ORDINALITY AS p(t,ord) WHERE name='sp344'"))
        limit = re.search(r"LIMIT \$(\d+)", statement)
        offset = re.search(r"OFFSET \$(\d+)", statement)
        values = []
        for index, kind in enumerate(types, 1):
            if kind in ("integer", "bigint", "smallint"):
                deep = max(1, int(size * 0.8 / 25) - 1)
                value = 25 if limit and index == int(limit[1]) else (deep - 1) * 25 if offset and index == int(offset[1]) else 1
                values.append(str(value))
            elif kind == "text" or kind.startswith("character varying"):
                values.append("'%Raro%'" if name == "rare" else "'%Formacao%'")
            elif kind == "boolean":
                values.append("true")
            else:
                raise RuntimeError("Tipo de parâmetro não suportado no EXPLAIN: " + kind)
        execute = "EXECUTE sp344" + ("(" + ",".join(values) + ")" if values else "")
        plan = json.loads(sql("PREPARE sp344 AS " + statement +
            "; EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) " + execute))[0]
        nodes = []
        def visit(node):
            nodes.append({key: node[key] for key in ("Node Type", "Relation Name", "Index Name", "Actual Rows")
                          if key in node})
            for child in node.get("Plans", []):
                visit(child)
        visit(plan["Plan"])
        emit({"stage": "explain", "version": version, "size": size, "route": name,
              "planning_ms": plan["Planning Time"], "execution_ms": plan["Execution Time"],
              "shared_hit_blocks": plan["Plan"].get("Shared Hit Blocks", 0),
              "shared_read_blocks": plan["Plan"].get("Shared Read Blocks", 0),
              "statement": statement, "nodes": nodes})


def workload(client_list, path, profile):
    if profile == "sequential":
        return [client_list[i % len(client_list)].request(path) for i in range(8)]
    if profile == "paced":
        results = []
        for i in range(12):
            if i:
                time.sleep(0.175)
            results.append(client_list[i % len(client_list)].request(path))
        return results
    width = {"concurrent4": 4, "concurrent12": 12, "burst24": 24}[profile]
    results = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=width) as executor:
        for _ in range(2):
            barrier = threading.Barrier(width)
            def send(client):
                barrier.wait(timeout=15)
                return client.request(path)
            futures = [executor.submit(send, client_list[i % len(client_list)]) for i in range(width)]
            results.extend(f.result() for f in futures)
    return results


def measure(clients, name, path, profile, version, size, repeat):
    sql("SELECT pg_stat_statements_reset()")
    cpu0, rss0 = resources()
    wire0 = proxy.snapshot()
    start = time.perf_counter()
    results = workload(clients, path, profile)
    wall = time.perf_counter() - start
    wire1 = proxy.snapshot()
    cpu1, rss1 = resources()
    times = sorted(r[2] for r in results)
    statuses = {}
    for status, _, _, _ in results:
        statuses[str(status)] = statuses.get(str(status), 0) + 1
    emit({"stage": "measure", "version": version, "size": size, "route": name, "profile": profile,
          "repeat": repeat, "n": len(times), "p50_ms": statistics.median(times),
          "p95_ms": times[math.ceil(len(times) * .95) - 1], "max_ms": max(times),
          "stddev_ms": statistics.pstdev(times), "rps": len(times) / wall, "statuses": statuses,
          "cpu_seconds": round(cpu1 - cpu0, 4), "rss_before": rss0, "rss_after": rss1,
          "http_bytes": sum(len(r[1]) for r in results), "pg_sent_bytes": wire1[0] - wire0[0],
          "pg_received_bytes": wire1[1] - wire0[1], "pg": pg_stats()})
    if statuses != {"200": len(times)}:
        log.seek(0)
        for line in log.read().splitlines():
            try:
                entry = json.loads(line)
                state = entry.get("State", {})
                if entry.get("EventId") == 3301 and state.get("StatusCode", 0) >= 500:
                    emit({"stage": "failure", "outcome": state.get("Outcome"),
                          "sql_commands": state.get("SqlCommands"), "route": name})
            except (ValueError, AttributeError, TypeError):
                pass
        raise RuntimeError(f"Erros HTTP em {name}/{profile}: {statuses}")


try:
    if sql("SELECT current_database() || ':' || current_user") != "sp344bench:sp344lab":
        raise RuntimeError("Banco descartável esperado não encontrado.")
    if not (args.explain_existing or args.verify_ties) and sql('SELECT count(*) FROM "Usuarios"') != "0":
        raise RuntimeError("Use um banco descartável vazio para cada execução.")
except RuntimeError as exc:
    # O schema ainda não existe na primeira execução.
    if "does not exist" not in str(exc):
        raise

try:
    proxy = Proxy()
    threading.Thread(target=proxy.serve_forever, daemon=True).start()
    home = tempfile.TemporaryDirectory(prefix="sp344-home-", dir="/private/tmp")
    if args.verify_ties:
        if args.after is None:
            raise RuntimeError("Informe a candidata para verificar os empates.")
        sql("""UPDATE "Conteudos" SET "Titulo"='Empate de teste', "Ordem"=-1,
            "PublicadoEm"=timestamp '2024-01-01'
            WHERE "Slug" ~ '^sp344-item-0000[0-9][0-9]$'""")
        try:
            expected = json.loads(sql("""SELECT coalesce(json_agg("Id" ORDER BY "Id"),'[]')
                FROM "Conteudos" WHERE "Titulo"='Empate de teste' AND "Publicado" """))
            port = launch(args.after)
            client = Client("192.0.2.8")
            client.port = port
            pages = []
            for page in range(1, 5):
                path = f"/api/conteudos?pagina={page}&tamanhoPagina=25"
                first = [item["id"] for item in client.ok(path)["itens"]]
                second = [item["id"] for item in client.ok(path)["itens"]]
                if first != second:
                    raise RuntimeError("A página mudou durante a repetição.")
                pages.extend(first)
            if pages[:len(expected)] != expected or len(set(pages)) != len(pages):
                raise RuntimeError("Ordenação ou sobreposição inesperada nos empates.")
            private_status = client.request("/api/conteudos/sp344-item-000005")[0]
            admin_status = client.request("/api/admin/conteudos")[0]
            if private_status != 404 or admin_status != 401:
                raise RuntimeError("Visibilidade ou autorização inesperada.")
            emit({"stage": "pagination_ties", "tied_public_items": len(expected),
                  "pages_checked": 4, "private_status": private_status, "admin_status": admin_status})
            stop()
        finally:
            sql("""UPDATE "Conteudos" SET
                "Titulo"='Formacao ' || substring("Slug" from '[0-9]+$'),
                "Ordem"=substring("Slug" from '[0-9]+$')::int % 30,
                "PublicadoEm"=CASE WHEN "Publicado" THEN timestamp '2024-01-01'
                    + substring("Slug" from '[0-9]+$')::int * interval '1 second' ELSE NULL END
                WHERE "Titulo"='Empate de teste'""")
        raise SystemExit(0)
    if args.explain_existing:
        if args.after is None:
            raise RuntimeError("Informe a candidata para comparar os planos.")
        size = max(args.sizes)
        for version, directory in (("before", args.before), ("after", args.after)):
            port = launch(directory)
            client = Client("192.0.2.8")
            client.port = port
            for name in ("first", "deep", "broad", "rare"):
                sql("SELECT pg_stat_statements_reset()")
                if client.request(routes(size)[name])[0] != 200:
                    raise RuntimeError("Falha na requisição para EXPLAIN.")
                explain(name, version, size)
            stop()
        raise SystemExit(0)
    port = launch(args.before)
    clients = [Client(f"192.0.2.{i + 10}") for i in range(24)]
    admin = Client("192.0.2.90")
    for i, client in enumerate(clients):
        client.port = port
        client.authenticate(i)
    admin.port = port
    admin.authenticate(0, admin=True)
    stop()
    for size in args.sizes:
        sql((root / "conteudos-344-seed.sql").read_text(), [("size", size)])
        paths = routes(size)
        port = launch(args.before)
        for client in clients + [admin]:
            client.port = port
        references = {name: (admin if name.startswith("admin") or name == "unpublished" else clients[0]).ok(path)
                      for name, path in paths.items()}
        stop()
        versions = [("before", args.before)] + ([("after", args.after)] if args.after else [])
        if not args.diagnostics_only:
            for repeat in range(1, args.repetitions + 1):
                for version, directory in (versions if repeat % 2 else list(reversed(versions))):
                    port = launch(directory)
                    for client in clients + [admin]:
                        client.port = port
                    for name, path in paths.items():
                        client = admin if name.startswith("admin") or name == "unpublished" else clients[0]
                        if client.ok(path) != references[name]:
                            raise RuntimeError(f"Contrato divergente em {size}/{name}/{version}.")
                        client.request(path)
                        measure([client], name, path, "sequential", version, size, repeat)
                    for name in ("first", "deep", "broad"):
                        for profile in ("concurrent4", "concurrent12", "burst24"):
                            measure(clients, name, paths[name], profile, version, size, repeat)
                    measure(clients, "first", paths["first"], "paced", version, size, repeat)
                    stop()
        for version, directory in versions:
            port = launch(directory, diagnostic=True)
            for client in clients + [admin]:
                client.port = port
            for name, path in paths.items():
                diagnose(admin if name.startswith("admin") or name == "unpublished" else clients[0],
                         name, path, version, size)
            stop()
finally:
    stop()
    if proxy:
        proxy.shutdown()
        proxy.server_close()
    if home:
        home.cleanup()
