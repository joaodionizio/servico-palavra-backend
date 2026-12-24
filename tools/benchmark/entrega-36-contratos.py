#!/usr/bin/env python3
"""Compara contratos no laboratório descartável sp35-lab criado para a 3.6."""
import collections
import concurrent.futures
import gzip
import http.cookiejar
import json
import math
from pathlib import Path
import ssl
import statistics
import subprocess
import threading
import time
import urllib.request

ROOT = Path(__file__).resolve().parents[3]
OUT = ROOT / "servico-palavra-frontend/servico-palavra/docs/evidencias/entrega-3.6"
cfg = json.loads(Path("/private/tmp/sp35-lab/private.json").read_text())
BASE = f"https://127.0.0.1:{cfg['web']}/api/backend"
PG = "sp35-lab-postgres"

def docker(*args):
    return subprocess.check_output(["docker", *args], text=True).strip()

def sql(query):
    return docker("exec", PG, "psql", "-X", "-qAt", "-v", "ON_ERROR_STOP=1",
                  "-U", "sp35lab", "-d", "sp35lab", "-c", query)

def session(user):
    jar = http.cookiejar.CookieJar()
    opener = urllib.request.build_opener(
        urllib.request.HTTPSHandler(context=ssl._create_unverified_context()),
        urllib.request.HTTPCookieProcessor(jar))
    headers = {"x-sp35-lab-client": str(150 + user), "Content-Type": "application/json"}
    def request(path, data=None, token=None, encoding="gzip"):
        h = {**headers, "Accept-Encoding": encoding}
        if token: h["X-CSRF-TOKEN"] = token
        req = urllib.request.Request(BASE + path, headers=h,
            data=json.dumps(data).encode() if data is not None else None)
        start = time.perf_counter()
        with opener.open(req, timeout=30) as response:
            wire = response.read()
            enc = response.headers.get("Content-Encoding", "identity")
        body = gzip.decompress(wire) if enc == "gzip" else wire
        return json.loads(body), {"wire_bytes": len(wire), "body_bytes": len(body),
            "encoding": enc, "ms": (time.perf_counter()-start)*1000}
    token = request("/auth/csrf")[0]["data"]["token"]
    request("/auth/login", {"email": f"sp35-user-{user}@example.invalid", "senha": cfg["password"]}, token)
    def upstream(path, encoding):
        # A conexão local do gateway representa o trecho entre proxy e API.
        headers = {"x-sp35-lab-client": str(150 + user), "Accept-Encoding": encoding,
            "Cookie": "; ".join(f"{c.name}={c.value}" for c in jar)}
        url = f"http://127.0.0.1:{cfg['gateway']}/api" + path
        start = time.perf_counter()
        with urllib.request.urlopen(urllib.request.Request(url, headers=headers), timeout=30) as response:
            wire = response.read()
            enc = response.headers.get("Content-Encoding", "identity")
        body = gzip.decompress(wire) if enc == "gzip" else wire
        return {"wire_bytes": len(wire), "body_bytes": len(body), "encoding": enc,
            "ms": (time.perf_counter()-start)*1000}
    return request, upstream

def percentile(values, p):
    return sorted(values)[max(0, math.ceil(len(values)*p)-1)]

def process_sample():
    pids = ",".join(str(pid) for pid in cfg["pids"])
    rows = subprocess.check_output(["ps", "-p", pids, "-o", "pid=,%cpu=,rss=,time="], text=True)
    return [{"pid": int(p), "cpu_percent": float(cpu), "rss_kib": int(rss), "cpu_time": elapsed}
            for p, cpu, rss, elapsed in (line.split() for line in rows.splitlines())]

def main():
    label = docker("inspect", "--format", '{{index .Config.Labels "servico-palavra.task"}}', PG)
    assert label == "entrega-3.5-local", "PostgreSQL fora do laboratório."
    samples_cpu = []
    samples_database = []
    stop = threading.Event()
    def monitor():
        while not stop.is_set():
            samples_cpu.append(process_sample())
            stop.wait(0.5)
    def monitor_database():
        while not stop.is_set():
            stats = json.loads(docker("stats", "--no-stream", "--format", "{{json .}}", PG))
            connections = int(sql("SELECT count(*) FROM pg_stat_activity WHERE datname=current_database()"))
            samples_database.append({"cpu": stats["CPUPerc"], "memory": stats["MemUsage"],
                "connections": connections})
            stop.wait(0.5)
    monitor_thread = threading.Thread(target=monitor, daemon=True)
    database_thread = threading.Thread(target=monitor_database, daemon=True)
    monitor_thread.start()
    database_thread.start()
    request, _ = session(12)
    plan = request("/planos-biblicos/ativo")[0]["data"]["id"]
    history = request("/planos-biblicos/me/historico")[0]["data"]
    historical = next(p["id"] for p in history if p["status"] == "Substituido")
    # Cada entrada representa a sequência observada pelo cliente.
    journeys = {
        "dashboard": (["/dashboard/me"], ["/dashboard/me"]),
        "plano": (["/planos-biblicos/ativo", f"/planos-biblicos/{plan}/dias"],
                  ["/planos-biblicos/me/ativo/resumo"]),
        "cronograma": (["/planos-biblicos/ativo", f"/planos-biblicos/{plan}/dias"],
                       ["/planos-biblicos/me/ativo/cronograma"]),
        "historico": (["/planos-biblicos/me/historico", f"/planos-biblicos/{historical}/dias"],)*2,
        "formacoes": (["/conteudos?pagina=1&tamanhoPagina=12", "/categorias"],)*2,
        "detalhe": (["/conteudos/sp344-item-000001"],)*2,
        "favoritos": (["/favoritos"],)*2,
    }
    results = []
    for index, (name, versions) in enumerate(journeys.items(), 1):
        request, upstream = session(index)
        own_plan = request("/planos-biblicos/ativo")[0]["data"]["id"]
        own_history = request("/planos-biblicos/me/historico")[0]["data"]
        own_historical = next(p["id"] for p in own_history if p["status"] == "Substituido")
        versions = [[p.replace(plan, own_plan).replace(historical, own_historical) for p in paths]
                    for paths in versions]
        for version, paths in zip(("legacy", "candidate"), versions):
            # Reset somente no contêiner cuja propriedade foi verificada.
            sql("SELECT pg_stat_statements_reset()")
            samples = []
            for i in range(12):
                start = time.perf_counter()
                stats = []
                # A tela de formações busca categorias e itens independentemente.
                if name == "formacoes":
                    with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
                        stats = list(pool.map(lambda p: request(p)[1], paths))
                else:
                    for p in paths:
                        stats.append(request(p, encoding="identity" if version == "legacy" else "gzip")[1])
                samples.append({"ms": (time.perf_counter()-start)*1000, "requests": len(stats),
                    "wire_bytes": sum(s["wire_bytes"] for s in stats),
                    "body_bytes": sum(s["body_bytes"] for s in stats),
                    "encodings": sorted(set(s["encoding"] for s in stats)),
                    "waterfall": [{"path": p, "duration_ms": s["ms"],
                        "start_ms": 0 if name == "formacoes" else sum(t["ms"] for t in stats[:j])}
                        for j, (p, s) in enumerate(zip(paths, stats))]})
            db = json.loads(sql("""SELECT json_build_object('calls',coalesce(sum(calls),0),
                'exec_ms',coalesce(sum(total_exec_time),0),'rows',coalesce(sum(rows),0))
                FROM pg_stat_statements WHERE dbid=(SELECT oid FROM pg_database WHERE datname=current_database())
                AND query NOT LIKE '%pg_stat%'"""))
            results.append({"journey": name, "version": version, "samples": samples, "sql": db,
                "p50_ms": statistics.median(s["ms"] for s in samples),
                "p95_ms": percentile([s["ms"] for s in samples], .95)})
        if name == "cronograma":
            path = versions[1][0]
            results.append({"journey": name, "version": "upstream-compression",
                "identity": upstream(path, "identity"), "gzip": upstream(path, "gzip")})
    stop.set()
    monitor_thread.join()
    database_thread.join()
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT/"contratos-http-sql.json").write_text(json.dumps(results, indent=2)+"\n")
    (OUT/"processos.json").write_text(json.dumps(samples_cpu, indent=2)+"\n")
    (OUT/"postgresql-recursos.json").write_text(json.dumps(samples_database, indent=2)+"\n")

if __name__ == "__main__": main()
