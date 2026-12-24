#!/usr/bin/env python3
"""Comparações alternadas no laboratório isolado da 3.4.5.1."""
import argparse
import concurrent.futures
import hashlib
import hmac
import http.client
from http.cookies import SimpleCookie
import json
import math
from pathlib import Path
import socket
import statistics
import subprocess
import threading
import time
import uuid

PRIVATE = Path("/private/tmp/sp3451-private.json")
config = json.loads(PRIVATE.read_text())
lab = config["lab"]
LABEL = "entrega-3.4.5.1"
def run(*args, input=None):
    r = subprocess.run(args, input=input, text=True, capture_output=True)
    if r.returncode:
        raise RuntimeError(f"{args[0]} {args[1]} falhou: {r.stderr[-400:]}")
    return r.stdout.strip()
for name in ("api", "separate", "pool", "pg"):
    assert run("docker", "inspect", "--format", '{{ index .Config.Labels "servico-palavra.task" }}',
               lab+"-"+name) == LABEL
def sql(statement):
    return run("docker", "exec", "-i", lab+"-pg", "psql", "-X", "-qAt", "-v", "ON_ERROR_STOP=1",
               "-U", "sp3451lab", "-d", "sp3451lab", input=statement)
def emit(data):
    print(json.dumps(data, ensure_ascii=False), flush=True)

class Client:
    def __init__(self, i):
        self.i = i
        self.ip = f"192.0.2.{i+10}"
        self.cookies = SimpleCookie()
        self.csrf = None
    def request(self, variant, path, method="GET", body=None, timeout=120):
        fields = ["v1", str(int(time.time())), uuid.uuid4().hex, self.ip]
        signature = hmac.new(bytes.fromhex(config["key"]), "\n".join(fields+[method, path]).encode(),
                             hashlib.sha256).hexdigest()
        headers = {"X-ServicoPalavra-Client-Identity": "|".join(fields+[signature]), "Accept":"application/json"}
        if self.cookies:
            headers["Cookie"] = "; ".join(f"{k}={v.value}" for k,v in self.cookies.items())
        if self.csrf:
            headers["X-CSRF-TOKEN"] = self.csrf
        if body is not None:
            headers["Content-Type"] = "application/json"
        conn = http.client.HTTPConnection("127.0.0.1", config["ports"][variant], timeout=timeout)
        start = time.perf_counter()
        try:
            conn.request(method, path, json.dumps(body) if body is not None else None, headers)
            response = conn.getresponse()
            payload = response.read()
            for k,v in response.getheaders():
                if k.lower() == "set-cookie":
                    self.cookies.load(v)
            return response.status, payload, (time.perf_counter()-start)*1000
        except (OSError, http.client.HTTPException) as e:
            return 0, type(e).__name__.encode(), (time.perf_counter()-start)*1000
        finally:
            conn.close()
    def ok(self, variant, path, method="GET", body=None):
        status, payload, _ = self.request(variant, path, method, body)
        if status != 200:
            raise RuntimeError(f"{variant} {path} HTTP {status}")
        return json.loads(payload)["data"]
    def login(self):
        self.csrf = self.ok("api", "/api/auth/csrf")["token"]
        email = "sp3451-admin@example.invalid" if self.i == 0 else f"sp3451-load-{self.i}@example.invalid"
        self.ok("api", "/api/auth/login", "POST", {"email":email,"senha":config["password"]})

indexes = {
    "contents": ['"Conteudos" ("Ordem", (COALESCE("PublicadoEm", "CriadoEm")) DESC, "Titulo", "Id") WHERE "Publicado"'],
    "dashboard": ['"Conteudos" ((COALESCE("PublicadoEm", "CriadoEm")) DESC, "Titulo") WHERE "Publicado"'],
    "trgm": [f'"Conteudos" USING gin ("{col}" gin_trgm_ops)' for col in ("Titulo","Resumo","Descricao")]
}
names = {"contents":["contents"], "dashboard":["dashboard"], "trgm":["trgm_titulo","trgm_resumo","trgm_descricao"]}
groups = {"baseline":[], "contents":["contents"], "dashboard":["dashboard"], "trgm":["trgm"],
          "both":["contents","dashboard"]}
def clear():
    for group in names.values():
        for name in group:
            sql(f'DROP INDEX IF EXISTS "sp3451_{name}"')
def select_group(group, record=False):
    clear()
    for key in groups[group]:
        if key == "trgm":
            sql("CREATE EXTENSION IF NOT EXISTS pg_trgm")
        for name, definition in zip(names[key], indexes[key]):
            start = time.perf_counter()
            sql(f'CREATE INDEX "sp3451_{name}" ON {definition}')
            if record:
                size = int(sql(f"""SELECT pg_relation_size('"sp3451_{name}"')"""))
                emit({"stage":"index","group":group,"name":name,"bytes":size,
                      "build_ms":(time.perf_counter()-start)*1000})
    sql('ANALYZE "Conteudos"')
def runtime(variant):
    with socket.create_connection(("127.0.0.1", config["metrics"][variant]), timeout=10) as conn:
        with conn.makefile("rb") as f:
            return json.loads(f.readline())
def cgroup(name):
    output = run("docker", "exec", lab+"-"+name, "sh", "-c",
        "cat /sys/fs/cgroup/cpu.stat /sys/fs/cgroup/memory.current /sys/fs/cgroup/memory.peak "
        "/sys/class/net/eth0/statistics/rx_bytes /sys/class/net/eth0/statistics/tx_bytes").splitlines()
    v = dict(line.split() for line in output[:-4])
    return {"cpu_us":int(v["usage_usec"]), "throttled_us":int(v["throttled_usec"]),
            "memory":int(output[-4]), "peak":int(output[-3]), "rx":int(output[-2]), "tx":int(output[-1])}
def physical():
    return json.loads(sql("""SELECT coalesce(json_agg(pid),'[]') FROM pg_stat_activity
        WHERE application_name LIKE 'sp3451-%'"""))
def measure(clients, group, variant, route, width, repeat, waves=1):
    paths = {"dashboard":"/api/dashboard/me", "contents":"/api/conteudos?pagina=1&tamanhoPagina=25",
             "rare":"/api/conteudos?busca=Raro&pagina=1&tamanhoPagina=25",
             "broad":"/api/conteudos?busca=Formacao&pagina=800&tamanhoPagina=25"}
    path = paths[route]
    for client in clients[:2]:
        client.ok(variant, path)
    sql("SELECT pg_stat_statements_reset()")
    before, rb, pg_before, pids = cgroup(variant), runtime(variant), cgroup("pg"), physical()
    results = []
    start = time.perf_counter()
    with concurrent.futures.ThreadPoolExecutor(max_workers=width) as executor:
        for pos in range(0, len(clients)*waves, width):
            batch = [clients[i % len(clients)] for i in range(pos, pos+width)]
            barrier = threading.Barrier(len(batch))
            def send(client):
                barrier.wait()
                return client.request(variant, path)
            results.extend(f.result() for f in [executor.submit(send,c) for c in batch])
    wall = time.perf_counter()-start
    after, ra, pg_after = cgroup(variant), runtime(variant), cgroup("pg")
    pids += physical()
    pg_stats = json.loads(sql("""SELECT coalesce(json_agg(x),'[]') FROM (
      SELECT sum(calls)::bigint calls, sum(total_exec_time) ms, sum(wal_bytes) wal_bytes,
      sum(rows)::bigint rows, sum(shared_blks_hit)::bigint hits, sum(shared_blks_read)::bigint reads
      FROM pg_stat_statements WHERE dbid=(SELECT oid FROM pg_database WHERE datname=current_database())
      AND query NOT ILIKE '%pg_stat_statements%' AND query NOT ILIKE '%pg_stat_activity%') x"""))
    times = sorted(r[2] for r in results)
    statuses = {}
    for status, _, _ in results:
        statuses[str(status)] = statuses.get(str(status), 0)+1
    emit({"stage":"measure","group":group,"variant":variant,"route":route,"width":width,"repeat":repeat,
          "waves":waves,"n":len(times),"p50_ms":statistics.median(times),"p95_ms":times[math.ceil(.95*len(times))-1],
          "max_ms":max(times),"rps":len(times)/wall,"statuses":statuses,
          "http_bytes":sum(len(r[1]) for r in results),
          "api_delta":{k:after[k]-before[k] for k in ("cpu_us","throttled_us","rx","tx")},
          "pg_delta":{k:pg_after[k]-pg_before[k] for k in ("cpu_us","throttled_us","rx","tx")},
          "api_memory":after["memory"],"api_peak":after["peak"],"pg_memory":pg_after["memory"],
          "pg_peak":pg_after["peak"],
          "runtime_delta":{k:ra[k]-rb[k] for k in ("cpu_ms","allocated","gen0","gen1","gen2","commands","opens","sql_ms","open_ms")},
          "threads_after":ra["threads"],"pending_after":ra["pending"],"physical_pids_observed":len(set(pids)),
          "pg_stats":pg_stats})
def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("--rounds",type=int,default=4)
    parser.add_argument("--sustained", action="store_true")
    args=parser.parse_args()
    clients=[Client(i) for i in range(12)]
    for c in clients:
        c.login()
    for c in clients:
        a=c.ok("api","/api/dashboard/me")
        b=c.ok("separate","/api/dashboard/me")
        if a != b:
            raise RuntimeError("Respostas dos dashboards diferem para um usuário sintético.")
    emit({"stage":"equivalence","users":len(clients),"equal":True})
    order=["baseline","contents","dashboard","trgm","both"]
    try:
        for repeat in range(1,args.rounds+1):
            current=order if repeat%2 else list(reversed(order))
            if repeat>2:
                shift=(repeat-1)//2
                current=current[shift:]+current[:shift]
            if args.sustained and repeat == 3:
                time.sleep(65)  # Renova a janela fixa de rate limiting entre blocos.
            for group in current:
                select_group(group,record=repeat==1)
                if args.sustained:
                    measure(clients,group,"api","dashboard",12,repeat,waves=5)
                    if group == "baseline":
                        measure(clients,group,"separate","dashboard",12,repeat,waves=5)
                    continue
                for width in (1,4,12):
                    measure(clients,group,"api","dashboard",width,repeat)
                if group in ("baseline","contents","trgm"):
                    for route in ("contents","rare","broad"):
                        measure(clients,group,"api",route,4,repeat)
                if group == "baseline":
                    for width in (1,4,12):
                        measure(clients,group,"separate","dashboard",width,repeat)
    finally:
        clear()
if __name__ == "__main__":
    main()
