#!/usr/bin/env python3
"""Ensaios locais de inicialização. Todos os recursos Docker têm rótulo exclusivo."""
import argparse
import concurrent.futures
import hashlib
import hmac
import http.client
import http.cookies
import json
import os
from pathlib import Path
import secrets
import statistics
import subprocess
import time
import uuid

ROOT = Path(__file__).resolve().parents[2]
LABEL = "servico-palavra.task"


def percentile(values, p):
    return sorted(values)[max(0, __import__("math").ceil(len(values) * p) - 1)]


def summary(values):
    return {"p50": statistics.median(values), "p95": percentile(values, .95), "max": max(values)}


class Lab:
    def __init__(self, publish):
        self.tag = "sp37-" + uuid.uuid4().hex[:12]
        self.network = self.tag + "-net"
        self.volume = self.tag + "-data"
        self.pg, self.api, self.proxy = (self.tag + suffix for suffix in ("-db", "-api", "-proxy"))
        self.publish = str(Path(publish).resolve())
        self.containers = []
        self.network_created = False
        self.volume_created = False
        self.password = secrets.token_urlsafe(24)
        self.admin_password = "A9!" + secrets.token_urlsafe(20)
        self.key = secrets.token_hex(32)
        self.env = os.environ.copy()
        self.env.update(POSTGRES_PASSWORD=self.password, INITIAL_ADMIN_PASSWORD=self.admin_password,
                        TRUSTED_CLIENT_IDENTITY_KEY=self.key)
        self.port = None

    def docker(self, *args, env=None, check=True):
        result = subprocess.run(["docker", *args], env=env or self.env, capture_output=True, text=True)
        if check and result.returncode:
            raise RuntimeError("Falha no Docker durante " + args[0])
        return result.stdout.strip() if check else result

    def create(self, name, *args):
        self.docker("create", "--pull=never", "--name", name, "--label", LABEL + "=" + self.tag,
                    "--network", self.network, *args)
        self.containers.append(name)

    def sql(self, statement):
        result = subprocess.run(["docker", "exec", "-i", self.pg, "psql", "-X", "-qAt", "-v",
            "ON_ERROR_STOP=1", "-U", "sp37lab", "-d", "sp37lab"], input=statement, capture_output=True, text=True)
        if result.returncode:
            raise RuntimeError("Falha no SQL do laboratório.")
        return result.stdout.strip()

    def wait_pg(self):
        end = time.monotonic() + 90
        while time.monotonic() < end:
            result = self.docker("exec", self.pg, "pg_isready", "-U", "sp37lab", "-d", "sp37lab", check=False)
            if result.returncode == 0:
                return
            time.sleep(.2)
        raise RuntimeError("PostgreSQL local indisponível.")

    def setup(self):
        self.docker("network", "create", "--label", LABEL + "=" + self.tag, self.network)
        self.network_created = True
        self.docker("volume", "create", "--label", LABEL + "=" + self.tag, self.volume)
        self.volume_created = True
        self.create(self.pg, "--network-alias", "sp37-db", "--mount", "type=volume,source=" + self.volume + ",target=/var/lib/postgresql",
            "-p", "127.0.0.1::5432", "-e", "POSTGRES_PASSWORD", "-e", "POSTGRES_USER=sp37lab",
            "-e", "POSTGRES_DB=sp37lab", "postgres:18", "-c", "shared_preload_libraries=pg_stat_statements")
        self.docker("start", self.pg)
        self.wait_pg()
        port = self.docker("port", self.pg, "5432/tcp").rsplit(":", 1)[1]
        env = self.env | {"SP37_FIXTURE_CONNECTION":
            f"Host=127.0.0.1;Port={port};Database=sp37lab;Username=sp37lab;Password={self.password};SSL Mode=Disable"}
        fixture = ROOT / "tools/benchmark/startup-fixture/bin/Release/net10.0/StartupFixture.dll"
        result = subprocess.run(["dotnet", str(fixture)], env=env, capture_output=True, text=True)
        if result.returncode:
            raise RuntimeError("Preparação do schema local falhou: " + result.stderr.splitlines()[-1][:200])
        self.sql("CREATE EXTENSION pg_stat_statements")
        self.create(self.proxy, "--network-alias", "sp37-proxy", "-e", "SP37_DELAY_MS=15", "-v",
            str(Path(__file__).with_name("entrega-37-latencia.py")) + ":/lab/proxy.py:ro", "--entrypoint", "python",
            "python:3.12-alpine", "/lab/proxy.py")
        self.docker("start", self.proxy)

    def create_api(self, limited=False, delayed=False, host_port=None):
        host = "sp37-proxy" if delayed else "sp37-db"
        self.env.update(ConnectionStrings__DefaultConnection=
            f"Host={host};Port=5432;Database=sp37lab;Username=sp37lab;Password={self.password};SSL Mode=Disable",
            INITIAL_ADMIN_EMAIL="sp37-admin@example.invalid", INITIAL_ADMIN_NAME="Administrador sintético")
        args = ["-p", f"127.0.0.1:{host_port or ''}:8080", "-w", "/app", "-v", self.publish + ":/app:ro",
            "-e", "ConnectionStrings__DefaultConnection", "-e", "INITIAL_ADMIN_PASSWORD", "-e", "INITIAL_ADMIN_EMAIL",
            "-e", "INITIAL_ADMIN_NAME", "-e", "TRUSTED_CLIENT_IDENTITY_KEY", "-e", "TrustedClientIdentity__Mode=required",
            "-e", "Maintenance__Mode=open", "-e", "DATABASE_PROVIDER=postgresql", "-e", "ASPNETCORE_ENVIRONMENT=Staging",
            "-e", "ASPNETCORE_URLS=http://0.0.0.0:8080", "-e", "STARTUP_DIAGNOSTICS=true", "--entrypoint", "/app/ServicoPalavra.Api"]
        if limited:
            args = ["--cpus", "0.1", "--memory", "512m", *args]
        self.create(self.api, *args, "postgres:18")

    def remove_api(self):
        if self.api in self.containers:
            self.remove(self.api)
            self.containers.remove(self.api)

    def remove(self, name):
        label = self.docker("inspect", "--format", '{{index .Config.Labels "' + LABEL + '"}}', name)
        if label != self.tag:
            raise RuntimeError("Recurso fora do laboratório.")
        self.docker("rm", "-f", name)

    def start_api(self):
        started = time.perf_counter()
        self.docker("start", self.api)
        self.port = int(self.docker("port", self.api, "8080/tcp").rsplit(":", 1)[1])
        end = started + 180
        while time.perf_counter() < end:
            try:
                status, _, _ = self.request("GET", "/health", signed=False, timeout=1)
                if status == 200:
                    return (time.perf_counter() - started) * 1000
            except (OSError, http.client.HTTPException):
                pass
            if self.docker("inspect", "--format", "{{.State.Running}}", self.api) != "true":
                break
            time.sleep(.1)
        raise RuntimeError("API local não ficou pronta.")

    def request(self, method, path, data=None, cookies=None, csrf=None, signed=True, timeout=90, identity=1):
        headers = {"Accept-Encoding": "identity"}
        if signed:
            fields = ["v1", str(int(time.time())), uuid.uuid4().hex, f"192.0.2.{identity}"]
            signature = hmac.new(bytes.fromhex(self.key), "\n".join([*fields, method, path]).encode(), hashlib.sha256).hexdigest()
            headers["X-ServicoPalavra-Client-Identity"] = "|".join([*fields, signature])
        if cookies:
            headers["Cookie"] = "; ".join(f"{k}={v}" for k, v in cookies.items())
        if csrf:
            headers["X-CSRF-TOKEN"] = csrf
        body = None if data is None else json.dumps(data)
        if body:
            headers["Content-Type"] = "application/json"
        conn = http.client.HTTPConnection("127.0.0.1", self.port, timeout=timeout)
        try:
            conn.request(method, path, body, headers)
            response = conn.getresponse()
            wire = response.read()
            if cookies is not None:
                for key, value in response.getheaders():
                    if key.lower() == "set-cookie":
                        parsed = http.cookies.SimpleCookie()
                        parsed.load(value)
                        cookies.update({k: v.value for k, v in parsed.items()})
            return response.status, wire, len(wire)
        finally:
            conn.close()

    def login(self):
        cookies = {}
        status, body, _ = self.request("GET", "/api/auth/csrf", cookies=cookies)
        if status != 200:
            raise RuntimeError("CSRF local falhou.")
        token = json.loads(body)["data"]["token"]
        status, _, _ = self.request("POST", "/api/auth/login", {"email": "sp37-admin@example.invalid", "senha": self.admin_password}, cookies, token)
        if status != 200:
            raise RuntimeError("Login local falhou: HTTP " + str(status))
        return cookies

    def seed_plan(self):
        self.sql('''INSERT INTO "PlanosBiblicosUsuario" ("Id","UsuarioId","Nome","DuracaoDias","DuracaoMeses","DuracaoAnos","DataInicio","DataFimPrevista","Ativo","Status","ModoCriacao","OrdemInicio","CriadoEm")
          SELECT md5('sp37-plan')::uuid,"Id",'Plano sintético',365,0,1,CURRENT_DATE-30,CURRENT_DATE+334,true,1,1,1,now()
          FROM "Usuarios" WHERE "Email"='sp37-admin@example.invalid';
          INSERT INTO "PlanosBiblicosDias" ("Id","PlanoBiblicoUsuarioId","DiaNumero","MesNumero","DataPrevista","LeiturasTexto","CriadoEm")
          SELECT md5('sp37-day-'||d)::uuid,md5('sp37-plan')::uuid,d,1+(d-1)/30,CURRENT_DATE-31+d,'Leitura sintética '||d,now() FROM generate_series(1,365) d;
          INSERT INTO "ProgressosLeitura" ("Id","UsuarioId","PlanoBiblicoDiaId","Concluido","ConcluidoEm","CriadoEm","AtualizadoEm")
          SELECT md5('sp37-progress-'||d)::uuid,u."Id",md5('sp37-day-'||d)::uuid,true,now(),now(),now()
          FROM "Usuarios" u CROSS JOIN generate_series(1,31) d WHERE u."Email"='sp37-admin@example.invalid';''')

    def stages(self):
        lines = self.docker("logs", self.api).splitlines()
        stages = {}
        for line in lines:
            try:
                event = json.loads(line)
                state = event.get("State") or {}
                if "Stage" in state and "DurationMs" in state:
                    stage = state["Stage"]
                    stages[stage] = stages.get(stage, 0) + float(state["DurationMs"])
                if "ElapsedMs" in state and "Application ready" in event.get("Message", ""):
                    stages["main_to_app_built_ms"] = float(state["ElapsedMs"])
            except (ValueError, TypeError):
                pass
        return stages

    def stats(self):
        data = json.loads(self.docker("stats", "--no-stream", "--format", "{{json .}}", self.api))
        cpu = self.docker("exec", self.api, "cat", "/sys/fs/cgroup/cpu.stat")
        memory = self.docker("exec", self.api, "cat", "/sys/fs/cgroup/memory.peak", check=False)
        usage = dict(line.split() for line in cpu.splitlines())
        return {"cpu_percent": data["CPUPerc"], "memory": data["MemUsage"],
                "cpu_usage_usec": int(usage["usage_usec"]),
                "memory_peak_bytes": int(memory.stdout.strip()) if memory.returncode == 0 else None}

    def clean(self):
        for name in reversed(self.containers):
            self.remove(name)
        if self.network_created:
            label = self.docker("network", "inspect", "--format", '{{index .Labels "' + LABEL + '"}}', self.network)
            if label != self.tag:
                raise RuntimeError("Rede fora do laboratório.")
            self.docker("network", "rm", self.network)
        if self.volume_created:
            label = self.docker("volume", "inspect", "--format", '{{index .Labels "' + LABEL + '"}}', self.volume)
            if label != self.tag:
                raise RuntimeError("Volume fora do laboratório.")
            self.docker("volume", "rm", self.volume)


def run(lab, rounds):
    lab.setup()
    rows = []
    # Primeiro bootstrap com schema pronto e seed ainda ausente.
    lab.create_api()
    initial = lab.start_api()
    rows.append({"scenario": "first_seed", "ready_ms": initial, "stages": lab.stages()})
    lab.seed_plan()
    lab.remove_api()
    for limited in (False, True):
        for i in range(rounds):
            lab.create_api(limited=limited)
            ready = lab.start_api()
            start = time.perf_counter()
            cookies = lab.login()
            login_ms = (time.perf_counter() - start) * 1000
            start = time.perf_counter()
            status, _, size = lab.request("GET", "/api/dashboard/me", cookies=cookies)
            dashboard = (time.perf_counter() - start) * 1000
            if status != 200:
                raise RuntimeError("Dashboard local falhou.")
            start = time.perf_counter()
            warm_status, _, warm_size = lab.request("GET", "/api/dashboard/me", cookies=cookies)
            warm_ms = (time.perf_counter() - start) * 1000
            if warm_status != 200:
                raise RuntimeError("Dashboard aquecido falhou.")
            rows.append({"scenario": "limited" if limited else "cold_api", "repeat": i + 1, "ready_ms": ready,
                "login_ms": login_ms, "dashboard_ms": dashboard, "dashboard_bytes": size,
                "warm_dashboard_ms": warm_ms, "warm_dashboard_bytes": warm_size,
                "stages": lab.stages(), "resources": lab.stats()})
            lab.remove_api()
    # Reinício do banco com API aquecida e recuperação sem repetir a escrita de login.
    lab.create_api()
    lab.start_api()
    cookies = lab.login()
    lab.docker("stop", "-t", "3", lab.pg)
    start = time.perf_counter()
    status, _, _ = lab.request("GET", "/api/auth/me", cookies=cookies)
    unavailable_ms = (time.perf_counter() - start) * 1000
    lab.docker("start", lab.pg)
    lab.wait_pg()
    start = time.perf_counter()
    recovered, _, _ = lab.request("GET", "/api/auth/me", cookies=cookies)
    rows.append({"scenario": "db_recovery", "unavailable_status": status, "unavailable_ms": unavailable_ms,
        "recovered_status": recovered, "recovered_request_ms": (time.perf_counter() - start) * 1000})
    lab.remove_api()
    # Banco reiniciado antes da API, com volume exclusivo do laboratório.
    start = time.perf_counter()
    lab.docker("stop", "-t", "3", lab.pg)
    lab.docker("start", lab.pg)
    lab.wait_pg()
    pg_ms = (time.perf_counter() - start) * 1000
    lab.create_api()
    rows.append({"scenario": "cold_both", "postgres_restart_ms": pg_ms, "api_ready_ms": lab.start_api(), "stages": lab.stages()})
    lab.remove_api()
    for i in range(rounds):
        lab.create_api(delayed=True)
        ready = lab.start_api()
        rows.append({"scenario": "cold_api_delayed", "repeat": i + 1, "ready_ms": ready, "stages": lab.stages()})
        lab.remove_api()
    # Comparação das leituras com latência de 15 ms por bloco e sentido.
    for delayed in (False, True):
        lab.create_api(delayed=delayed)
        lab.start_api()
        cookies = lab.login()
        plan = json.loads(lab.request("GET", "/api/planos-biblicos/ativo", cookies=cookies)[1])["data"]["id"]
        for concurrency in (1, 4):
            for version in ("legacy", "summary"):
                paths = (["/api/planos-biblicos/ativo", f"/api/planos-biblicos/{plan}/dias"] if version == "legacy"
                         else ["/api/planos-biblicos/me/ativo/resumo"])
                lab.sql("SELECT pg_stat_statements_reset()")
                def sample(_):
                    start = time.perf_counter()
                    responses = [lab.request("GET", path, cookies=cookies) for path in paths]
                    if any(r[0] != 200 for r in responses):
                        raise RuntimeError("Leitura local falhou.")
                    return (time.perf_counter() - start) * 1000, sum(r[2] for r in responses)
                with concurrent.futures.ThreadPoolExecutor(max_workers=concurrency) as pool:
                    samples = list(pool.map(sample, range(12)))
                sql = lab.sql("SELECT coalesce(sum(calls),0) FROM pg_stat_statements WHERE dbid=(SELECT oid FROM pg_database WHERE datname=current_database()) AND query NOT LIKE '%pg_stat%'")
                rows.append({"scenario": "summary_comparison", "delay_ms_per_direction": 15 if delayed else 0,
                    "concurrency": concurrency, "version": version, "latency_ms": summary([s[0] for s in samples]),
                    "body_bytes": statistics.median(s[1] for s in samples), "sql_calls": int(sql), "samples": samples})
        lab.remove_api()
    return rows


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--publish", required=True)
    parser.add_argument("--output", required=True)
    parser.add_argument("--rounds", type=int, default=3)
    args = parser.parse_args()
    if not 1 <= args.rounds <= 10:
        raise SystemExit("Número de rodadas inválido.")
    lab = Lab(args.publish)
    try:
        results = run(lab, args.rounds)
        output = Path(args.output)
        output.parent.mkdir(parents=True, exist_ok=True)
        output.write_text(json.dumps(results, indent=2) + "\n")
        print("Resultados gravados em", output)
    finally:
        lab.clean()
