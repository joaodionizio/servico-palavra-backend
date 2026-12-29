#!/usr/bin/env python3
"""Benchmark local da Entrega 3.3. PostgreSQL e APIs descartáveis, dados sintéticos.
Uso: python3 benchmark-container.py --before IMAGE --after IMAGE --platform linux/amd64
Requer Docker local e imagens descartáveis já construídas.
Nenhum segredo, SQL, corpo HTTP ou ID é emitido.
"""
import argparse
import base64
import hashlib
import hmac
import http.client
import json
import math
import socket
import re
import secrets
import statistics
import subprocess
import tempfile
import time
import uuid
from http.cookies import SimpleCookie
from pathlib import Path

parser = argparse.ArgumentParser()
parser.add_argument("--before", required=True, help="local baseline image")
parser.add_argument("--after", required=True, help="local instrumented image")
parser.add_argument("--platform", default="linux/amd64")
parser.add_argument("--repetitions", type=int, default=3)
parser.add_argument("--db-image", default="postgres:18.7")
args = parser.parse_args()
expected_arch = args.platform.split("/", 1)[1]
for image in (args.before, args.after, args.db_image):
    result = subprocess.run(["docker", "image", "inspect", "--format", "{{.Os}}|{{.Architecture}}", image],
                            capture_output=True, text=True)
    if result.returncode:
        raise SystemExit("A required local benchmark image is missing.")
    operating_system, architecture = result.stdout.strip().split("|", 1)
    if operating_system != "linux" or architecture != expected_arch:
        raise SystemExit(f"Benchmark image platform mismatch: expected linux/{expected_arch}.")
suffix = uuid.uuid4().hex[:10]
database = "sp33-db-" + suffix
network = "sp33-net-" + suffix
key, queue_key, db_password = (secrets.token_hex(n) for n in (32, 32, 20))
password = "A9!" + secrets.token_hex(20)
admin_email = "synthetic-admin@example.invalid"
api_container = None
database_port = None

def run(*parts, input=None):
    # Output may contain local synthetic SQL or container metadata. Keep in memory.
    result = subprocess.run(parts, text=True, input=input, capture_output=True)
    if result.returncode:
        raise RuntimeError(f'Local command failed: {parts[0]} {parts[1]} (exit {result.returncode}).')
    return result.stdout


def stop_api():
    global api_container
    if api_container:
        subprocess.run(["docker", "rm", "-f", api_container], capture_output=True)
    api_container = None


def sql(query):
    return run('docker', 'exec', '-i', database, 'psql', '-X', '-qAt', '-v', 'ON_ERROR_STOP=1', '-U', 'lab', '-d', 'lab', input=query).strip()


def emit(data):
    print(json.dumps(data, ensure_ascii=False), flush=True)


class Client:
    def __init__(self, port, ip='192.0.2.8', cookies=None):
        self.port, self.ip = port, ip
        self.cookies = SimpleCookie() if cookies is None else cookies
        self.csrf = None

    def request(self, path, method='GET', body=None, signed=True, invalid=False):
        correlation = str(uuid.uuid4())
        self.last_correlation = correlation
        fields = ['v1', str(int(time.time())), uuid.uuid4().hex, self.ip]
        signature = hmac.new(bytes.fromhex(key), '\n'.join(fields + [method, path]).encode(), hashlib.sha256).hexdigest()
        if invalid:
            signature = '0' * 64
        headers = {'X-Correlation-ID': correlation, 'Accept': 'application/json',
                   'traceparent': '00-' + correlation.replace('-', '') + '-' + uuid.uuid4().hex[:16] + '-01'}
        if signed:
            headers['X-ServicoPalavra-Client-Identity'] = '|'.join(fields + [signature])
        if self.cookies:
            headers['Cookie'] = '; '.join(f'{name}={value.value}' for name, value in self.cookies.items())
        if self.csrf:
            headers['X-CSRF-TOKEN'] = self.csrf
        if body is not None:
            headers['Content-Type'] = 'application/json'
        connection = http.client.HTTPConnection('127.0.0.1', self.port, timeout=120)
        start = time.perf_counter()
        try:
            connection.request(method, path, body=json.dumps(body) if body is not None else None, headers=headers)
            response = connection.getresponse()
            payload = response.read()
            elapsed = (time.perf_counter() - start) * 1000
            for name, value in response.getheaders():
                if name.lower() == 'set-cookie':
                    self.cookies.load(value)
            timing = re.search(r'app;dur=([\d.,]+)', response.getheader('Server-Timing', ''))
            return response.status, payload, elapsed, float(timing[1].replace(',', '.')) if timing else None, response.getheader('X-Correlation-ID') == correlation
        finally:
            connection.close()

    def ok(self, path, method='GET', body=None):
        result = self.request(path, method, body)
        if result[0] != 200:
            raise RuntimeError(f'Expected 200, got {result[0]} ({method}).')
        return json.loads(result[1])['data']

    def prepare_csrf(self):
        self.csrf = self.ok('/api/auth/csrf')['token']

    def register(self, address):
        self.prepare_csrf()
        user = self.ok('/api/auth/register', 'POST', {'nome': 'Synthetic member', 'email': address, 'senha': password})['usuario']
        return uuid.UUID(user['id'])

    def login(self, address):
        self.prepare_csrf()
        self.ok('/api/auth/login', 'POST', {'email': address, 'senha': password})


def launch(image, pfx, pfx_password, diagnostic=False):
    global api_container
    start = time.perf_counter()
    listener = socket.socket()
    listener.bind(("127.0.0.1", 0))
    port = listener.getsockname()[1]
    listener.close()
    api_container = "sp33-api-" + suffix + "-" + uuid.uuid4().hex[:5]
    environment = {
        "ASPNETCORE_ENVIRONMENT": "Production", "ASPNETCORE_URLS": "http://+:8080",
        "RENDER": "true", "DATABASE_PROVIDER": "postgresql",
        "ConnectionStrings__DefaultConnection": f"Host={database};Port=5432;Database=lab;Username=lab;Password={db_password};SSL Mode=Disable;Timeout=5;Command Timeout=5",
        "Maintenance__Mode": "open", "TrustedClientIdentity__Mode": "required",
        "TRUSTED_CLIENT_IDENTITY_KEY": key, "Email__PasswordReset__Enabled": "false",
        "Email__PasswordReset__Queue__HmacKey": queue_key,
        "DATA_PROTECTION_CERTIFICATE_BASE64": pfx, "DATA_PROTECTION_CERTIFICATE_PASSWORD": pfx_password,
        "INITIAL_ADMIN_EMAIL": admin_email, "INITIAL_ADMIN_PASSWORD": password, "INITIAL_ADMIN_NAME": "Synthetic admin"
    }
    if diagnostic:
        environment["Observability__SlowRequestThresholdMs"] = "1"
    command = ["docker", "run", "-d", "--name", api_container, "--platform", args.platform,
               "--cpus=2", "--memory=768m", "--network", network, "-p", "127.0.0.1::8080"]
    for name, value in environment.items():
        command.extend(["-e", name + "=" + value])
    command.append(image)
    run(*command)
    port_text = run("docker", "port", api_container, "8080/tcp").strip().splitlines()[0]
    port = int(port_text.rsplit(":", 1)[1])
    client = Client(port)
    until = start + 120
    while time.perf_counter() < until:
        state = run("docker", "inspect", "-f", "{{.State.Running}}|{{.State.ExitCode}}|{{.State.OOMKilled}}|{{.State.Error}}", api_container).strip()
        running, exit_code, oom, error = state.split("|", 3)
        if running != "true":
            logs = container_logs().decode(errors="replace")[-4000:]
            raise RuntimeError(f"API container exited before readiness: exit={exit_code}; oom={oom}; error={error}; logs={logs}")
        try:
            if client.request("/health", signed=False)[0] == 200:
                return port, round((time.perf_counter() - start)*1000, 2)
        except (OSError, http.client.HTTPException):
            pass
        time.sleep(.25)
    raise RuntimeError("API container did not reach readiness within 120 seconds.")


def metrics(samples):
    values = sorted(samples)
    return {'p50': round(statistics.median(values), 2), 'p95': round(values[math.ceil(len(values)*.95)-1], 2), 'max': round(values[-1], 2)}


def seed_plans(user):
    active, historical = uuid.uuid4(), uuid.uuid4()
    sql(f'''
INSERT INTO "PlanosBiblicosUsuario" ("Id","UsuarioId","Nome","DuracaoDias","DuracaoMeses","DuracaoAnos","DataInicio","DataFimPrevista","Ativo","Status","ModoCriacao","OrdemInicio","CriadoEm")
VALUES ('{historical}','{user}','Histórico sintético',3,1,0,CURRENT_DATE-12,CURRENT_DATE-10,false,5,1,1,now()-interval '12 days'),
       ('{active}','{user}','Plano sintético',5,1,0,CURRENT_DATE-3,CURRENT_DATE+1,true,1,1,1,now());
INSERT INTO "PlanosBiblicosDias" ("Id","PlanoBiblicoUsuarioId","DiaNumero","MesNumero","DataPrevista","LeiturasTexto","CriadoEm")
SELECT gen_random_uuid(),'{historical}',i,1,CURRENT_DATE-13+i,'Historical synthetic '||i,now() FROM generate_series(1,3) i;
INSERT INTO "PlanosBiblicosDias" ("Id","PlanoBiblicoUsuarioId","DiaNumero","MesNumero","DataPrevista","LeiturasTexto","CriadoEm")
SELECT gen_random_uuid(),'{active}',i,1,CURRENT_DATE-4+i,'Synthetic '||i,now() FROM generate_series(1,5) i;
INSERT INTO "ProgressosLeitura" ("Id","UsuarioId","PlanoBiblicoDiaId","Concluido","ConcluidoEm","CriadoEm")
SELECT gen_random_uuid(),'{user}',"Id",true,now(),now() FROM "PlanosBiblicosDias" WHERE "DiaNumero"=1 AND "PlanoBiblicoUsuarioId" IN ('{active}','{historical}');
''')
    return active, historical


def read_state(client, active, historical):
    paths = ['/api/dashboard/me', '/api/planos-biblicos/me/ativo', '/api/planos-biblicos/me/historico',
             f'/api/planos-biblicos/{active}/dias', f'/api/planos-biblicos/{active}/calendario/atrasos', f'/api/planos-biblicos/{historical}/dias']
    return [client.ok(path) for path in paths]


def state_summary():
    return sql('''SELECT count(*) FROM "__EFMigrationsHistory";
SELECT count(*) FROM "DataProtectionKeys";
SELECT md5(coalesce(string_agg("Xml",'' ORDER BY "Id"),'')) FROM "DataProtectionKeys";
SELECT count(*) FROM "PasswordResetEmailWork";
SELECT count(*) FROM "PasswordResetEmailReservations";''').splitlines()


def resources():
    output = run("docker", "exec", api_container, "/bin/sh", "-c",
                 "cat /sys/fs/cgroup/cpu.stat; printf 'memory.current '; cat /sys/fs/cgroup/memory.current; printf 'memory.peak '; cat /sys/fs/cgroup/memory.peak")
    values = {}
    for line in output.splitlines():
        fields = line.split()
        if len(fields) == 2:
            values[fields[0]] = int(fields[1])
    return values["usage_usec"] / 1_000_000, values["memory.current"], values["memory.peak"]


def container_logs():
    if not api_container:
        return b""
    result = subprocess.run(["docker", "logs", api_container], capture_output=True)
    return result.stdout + result.stderr

def emit(value):
    print(json.dumps(value, ensure_ascii=False), flush=True)

def measure(version, client, active, repeat):
    paths = {"auth": "/api/auth/me", "dashboard": "/api/dashboard/me",
             "content": "/api/conteudos?page=1&pageSize=12"}
    for path in paths.values():
        for _ in range(2):
            assert client.request(path)[0] == 200
    time.sleep(.3)
    logs_before = container_logs()
    cpu_before, mem_before, peak_before = resources()
    resource_memory_samples = [mem_before]
    memory_peak = peak_before
    start = time.perf_counter()
    results = {}
    for label, path in paths.items():
        sql("SELECT pg_stat_statements_reset();")
        samples = [client.request(path) for _ in range(30)]
        assert all(row[0] == 200 and row[3] is not None for row in samples), f"Unexpected HTTP/timing for {label}: {sorted(set(row[0] for row in samples))}"
        if version == "after" or label == "auth":
            assert all(row[4] for row in samples), f"Correlation mismatch for {label}"
        sql_calls, sql_ms = [float(value) for value in sql("""SELECT coalesce(sum(calls),0), round(coalesce(sum(total_exec_time),0)::numeric,3) FROM pg_stat_statements
            WHERE dbid=(SELECT oid FROM pg_database WHERE datname=current_database())
            AND query NOT ILIKE '%pg_stat_statements%';""").split("|")]
        cpu_checkpoint, memory_checkpoint, peak_checkpoint = resources()
        resource_memory_samples.append(memory_checkpoint)
        memory_peak = max(memory_peak, peak_checkpoint)
        results[label] = {"n": len(samples), "http_ms": metrics([r[2] for r in samples]),
                          "app_ms": metrics([r[3] for r in samples]), "correlations_match": all(r[4] for r in samples),
                          "sql_calls": int(sql_calls), "sql_calls_per_request": round(sql_calls / len(samples), 3),
                          "sql_total_duration_ms": sql_ms}
    elapsed = time.perf_counter() - start
    cpu_after, mem_after, peak_after = resources()
    resource_memory_samples.append(mem_after)
    memory_peak = max(memory_peak, peak_after)
    time.sleep(.3)
    logs_after = container_logs()
    delta_bytes = max(0, len(logs_after) - len(logs_before))
    delta_lines = max(0, len(logs_after.splitlines()) - len(logs_before.splitlines()))
    for value in (key, queue_key, db_password, password, *(c.value for c in client.cookies.values())):
        assert value.encode() not in logs_after, "Synthetic secret in local logs"
    cpu_seconds = max(0, cpu_after - cpu_before)
    emit({"version": version, "repeat": repeat, "routes": results,
          "sql_calls_total": sum(route["sql_calls"] for route in results.values()),
          "sql_total_duration_ms": round(sum(route["sql_total_duration_ms"] for route in results.values()), 3),
          "cpu_seconds": round(cpu_seconds, 4),
          "cpu_percent_one_core_average": round(cpu_seconds / elapsed * 100, 2) if elapsed else None,
          "cpu_percent_of_two_core_limit": round(cpu_seconds / elapsed * 50, 2) if elapsed else None,
          "memory_average_bytes_sampled": round(statistics.mean(resource_memory_samples)),
          "memory_max_bytes_cgroup": memory_peak, "memory_samples": len(resource_memory_samples),
          "memory_before_bytes": mem_before, "memory_after_bytes": mem_after,
          "wall_seconds": round(elapsed, 3), "log_bytes_estimate": delta_bytes,
          "log_lines_estimate": delta_lines, "secrets_absent": True})


try:
    with tempfile.TemporaryDirectory(prefix="sp33-cert-") as private:
        work = Path(private)
        pfx_password = secrets.token_hex(16)
        run("openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
            "-subj", "/CN=sp33-local", "-keyout", str(work/"key.pem"), "-out", str(work/"cert.pem"))
        run("openssl", "pkcs12", "-export", "-out", str(work/"key.pfx"), "-inkey", str(work/"key.pem"),
            "-in", str(work/"cert.pem"), "-passout", "pass:" + pfx_password)
        pfx = base64.b64encode((work/"key.pfx").read_bytes()).decode()
        run("docker", "network", "create", network)
        run("docker", "run", "-d", "--pull", "never", "--platform", args.platform, "--name", database,
            "--network", network, "-e", "POSTGRES_DB=lab", "-e", "POSTGRES_USER=lab", "-e", "POSTGRES_PASSWORD="+db_password,
            args.db_image, "-c", "shared_preload_libraries=pg_stat_statements",
            "-c", "pg_stat_statements.track=all")
        for _ in range(80):
            if subprocess.run(["docker", "exec", database, "pg_isready", "-h", "127.0.0.1", "-q"], capture_output=True).returncode == 0:
                break
            time.sleep(.25)
        else:
            raise RuntimeError("Disposable PostgreSQL did not start.")
        sql("CREATE EXTENSION pg_stat_statements;")
        port, cold = launch(args.before, pfx, pfx_password)
        emit({"stage": "before_readiness", "ms": cold, "cpu_limit": 2, "memory_limit_mib": 768, "limits_enforced": True})
        clients, states = [], []
        for i in range(args.repetitions):
            client = Client(port, f"192.0.2.{20+i}")
            user = client.register(f"synthetic-{i}@example.invalid")
            active, historical = seed_plans(user)
            clients.append(client)
            states.append((active, historical, read_state(client, active, historical)))
        for i, client in enumerate(clients):
            measure("before", client, states[i][0], i+1)
        stop_api()
        port, cold = launch(args.after, pfx, pfx_password)
        emit({"stage": "after_readiness", "ms": cold, "cpu_limit": 2, "memory_limit_mib": 768, "limits_enforced": True})
        for i, client in enumerate(clients):
            client.port = port
            active, historical, reference = states[i]
            assert read_state(client, active, historical) == reference, "Calendar or history changed"
            measure("after", client, active, i+1)
        # Local PostgreSQL outage and recovery, no writes while unavailable.
        run("docker", "stop", database)
        failed = clients[0].request("/api/auth/me")[0]
        assert failed >= 500, "Database outage must fail closed"
        run("docker", "start", database)
        for _ in range(80):
            if subprocess.run(["docker", "exec", database, "pg_isready", "-h", "127.0.0.1", "-q"], capture_output=True).returncode == 0:
                break
            time.sleep(.25)
        recovery_statuses = []
        for _ in range(20):
            recovered = clients[0].request("/api/auth/me")[0]
            recovery_statuses.append(recovered)
            if recovered == 200:
                break
            time.sleep(.25)
        if recovered != 200:
            raise RuntimeError(f"Database did not recover the existing synthetic session; statuses={recovery_statuses}")
        emit({"stage": "postgres_outage", "failed_status": failed, "recovered_status": recovered,
              "recovery_attempts": len(recovery_statuses), "same_cookie": True, "calendar_history_equal": True})
        stop_api()
        port, cold = launch(args.after, pfx, pfx_password, diagnostic=True)
        client = clients[0]
        client.port = port
        result = client.request("/api/dashboard/me?private=synthetic-private-marker")
        assert result[0] == 200 and result[4]
        time.sleep(.3)
        raw = container_logs()
        events = []
        for line in raw.splitlines():
            try:
                entry = json.loads(line)
                if entry.get("EventId") == 3301 and entry.get("State", {}).get("CorrelationId") == client.last_correlation:
                    events.append(entry["State"])
            except (ValueError, AttributeError):
                pass
        assert len(events) == 1, "Missing correlated request event"
        event = events[0]
        assert event["Route"] == "api/dashboard/me" and event["SqlCommands"] >= 1
        trace_matches = event.get("TraceId") == client.last_correlation.replace("-", "")
        assert b"synthetic-private-marker" not in raw, "Query value leaked into logs"
        emit({"stage": "correlated_sql_event", "request_correlation_matches": event.get("CorrelationId") == client.last_correlation,
              "trace_matches": trace_matches, "trace_present": bool(event.get("TraceId")), "normalized_route": True,
              "sql_commands": event["SqlCommands"], "connection_opens": event["ConnectionOpens"], "sql_duration_ms": event["SqlMs"],
              "connection_duration_ms": event["ConnectionMs"], "query_value_absent": True})
finally:
    stop_api()
    subprocess.run(["docker", "rm", "-f", database], capture_output=True)
    subprocess.run(["docker", "network", "rm", network], capture_output=True)
