#!/usr/bin/env python3
"""Comparação local alternada da 3.4.6 em PostgreSQL descartável."""
import argparse
import concurrent.futures as futures
import hashlib
import hmac
import http.client
from http.cookies import SimpleCookie
import json
import math
import os
from pathlib import Path
import runpy
import socket
import statistics
import subprocess
import threading
import time
import uuid

root = Path(__file__).resolve().parents[2]
lab = runpy.run_path(str(root / "tools/benchmark/entrega-346-lab.py"))
sql = lab["sql"]
config = json.loads((lab["HOME"] / "private.json").read_text())
out = root / "docs/evidencias/entrega-3.4.6"
out.mkdir(parents=True, exist_ok=True)
metrics_dll = root / "tools/benchmark/entrega-346-metrics/bin/Release/net10.0/Metrics.dll"

def emit(value):
    print(json.dumps(value, ensure_ascii=False), flush=True)

class Client:
    def __init__(self, port, email, plan, number):
        self.port, self.email, self.plan, self.number = port, email, plan, number
        self.cookies = SimpleCookie()
        self.csrf = None
        self.anonymous_csrf = None
        self.counter = 0
        self.lock = threading.Lock()
    def request(self, path, method="GET", body=None, fresh=False):
        with self.lock:
            self.counter += 1
            n = self.counter
        # Cada login utiliza uma identidade de rede sintética distinta.
        ip = f"198.18.{self.number + (100 if fresh else 0)}.{1 + n % 250}"
        fields = ["v1", str(int(time.time())), uuid.uuid4().hex, ip]
        signature = hmac.new(bytes.fromhex(config["key"]), "\n".join(fields + [method, path]).encode(), hashlib.sha256).hexdigest()
        headers = {"X-ServicoPalavra-Client-Identity": "|".join(fields + [signature]), "Accept": "application/json"}
        cookies = [(k,v) for k,v in self.cookies.items() if not fresh or k == "__Host-ServicoPalavra-Csrf"]
        if cookies:
            headers["Cookie"] = "; ".join(f"{k}={v.value}" for k,v in cookies)
        token = self.anonymous_csrf if fresh else self.csrf
        if token:
            headers["X-CSRF-TOKEN"] = token
        payload = json.dumps(body).encode() if body is not None else None
        if payload is not None:
            headers["Content-Type"] = "application/json"
        conn = http.client.HTTPConnection("127.0.0.1", self.port, timeout=90)
        start = time.perf_counter()
        try:
            conn.request(method, path, payload, headers)
            response = conn.getresponse()
            data = response.read()
            if not fresh:
                for k,v in response.getheaders():
                    if k.lower() == "set-cookie":
                        self.cookies.load(v)
            return response.status, data, (time.perf_counter()-start)*1000, len(payload or b"")
        except (OSError, http.client.HTTPException) as exc:
            return 0, type(exc).__name__.encode(), (time.perf_counter()-start)*1000, len(payload or b"")
        finally:
            conn.close()
    def ok(self, path, method="GET", body=None):
        status, payload, _, _ = self.request(path, method, body)
        if status != 200:
            raise RuntimeError(f"HTTP {status} em {method} {path}")
        return json.loads(payload)["data"]
    def login(self):
        self.csrf = self.ok("/api/auth/csrf")["token"]
        self.anonymous_csrf = self.csrf
        self.ok("/api/auth/login", "POST", {"email":self.email, "senha":config["password"]})
        self.csrf = self.ok("/api/auth/csrf")["token"]

def runtime(port):
    with socket.create_connection(("127.0.0.1", port), timeout=10) as c:
        return json.loads(c.makefile("rb").readline())

def pg_resource():
    data = lab["run"]("docker", "exec", lab["PG"], "sh", "-c",
        "cat /sys/fs/cgroup/cpu.stat /sys/fs/cgroup/memory.current /sys/fs/cgroup/memory.peak /sys/class/net/eth0/statistics/rx_bytes /sys/class/net/eth0/statistics/tx_bytes").splitlines()
    counters = dict(line.split() for line in data[:-4])
    return {"cpu_us":int(counters["usage_usec"]), "memory":int(data[-4]), "peak":int(data[-3]),
            "rx":int(data[-2]), "tx":int(data[-1])}

def pg_stats():
    return json.loads(sql("""SELECT json_build_object('calls',coalesce(sum(calls),0),
      'exec_ms',coalesce(sum(total_exec_time),0),'rows',coalesce(sum(rows),0),
      'wal_bytes',coalesce(sum(wal_bytes),0),'hits',coalesce(sum(shared_blks_hit),0),
      'reads',coalesce(sum(shared_blks_read),0))
      FROM pg_stat_statements WHERE dbid=(SELECT oid FROM pg_database WHERE datname=current_database())
      AND query NOT ILIKE '%pg_stat_statements%' AND query NOT ILIKE '%pg_stat_activity%'"""))

def connections():
    return json.loads(sql("""SELECT coalesce(json_object_agg(application_name,n),'{}') FROM
      (SELECT application_name,count(*) n FROM pg_stat_activity WHERE datname=current_database()
       AND application_name LIKE 'sp346-%' GROUP BY application_name) s"""))

def paths(plan):
    base = "/api/planos-biblicos"
    return {"me":"/api/auth/me", "dashboard":"/api/dashboard/me", "active":base+"/me/ativo",
      "history":base+"/me/historico", "days":base+"/"+plan+"/dias",
      "delays":base+"/"+plan+"/calendario/atrasos", "simulation":base+"/"+plan+"/calendario/simulacao",
      "position":base+"/progresso/posicao-atual", "contents":"/api/conteudos?pagina=1&tamanhoPagina=25",
      "filter":"/api/conteudos?busca=Raro&pagina=2&tamanhoPagina=25",
      "deep_page":"/api/conteudos?busca=Formacao&pagina=800&tamanhoPagina=25"}

def launch(directory, version):
    port, metrics = lab["free_port"](), lab["free_port"]()
    env = os.environ.copy()
    env.update({"ASPNETCORE_ENVIRONMENT":"Development","ASPNETCORE_URLS":f"http://127.0.0.1:{port}",
      "DATABASE_PROVIDER":"postgresql","Maintenance__Mode":"open","RENDER":"false",
      "ConnectionStrings__DefaultConnection":f"Host=127.0.0.1;Port={config['pg']};Database=sp346lab;Username=sp346lab;SSL Mode=Disable;Application Name=sp346-{version}",
      "TrustedClientIdentity__Mode":"required","TRUSTED_CLIENT_IDENTITY_KEY":config["key"],
      "Email__PasswordReset__Enabled":"false","Email__PasswordReset__Queue__HmacKey":config["key"],
      "DOTNET_STARTUP_HOOKS":str(metrics_dll),"SP346_METRICS_PORT":str(metrics)})
    log = (lab["HOME"] / f"benchmark-{version}.log").open("w")
    p = subprocess.Popen(["dotnet", str(directory/"src/ServicoPalavra.Api/bin/Release/net10.0/ServicoPalavra.Api.dll")],
                         cwd=directory/"src/ServicoPalavra.Api", env=env, stdout=log, stderr=subprocess.STDOUT)
    try:
        lab["wait_http"](port, "/health", tls=False)
        runtime(metrics)
    except BaseException:
        p.terminate(); p.wait(); log.close(); raise
    return p, log, port, metrics

def measure(version, clients, route, width, repeat, metric_port, login=False):
    sql("SELECT pg_stat_statements_reset()")
    before, pg_before = runtime(metric_port), pg_resource()
    conn_before = connections()
    def send(c, barrier):
        barrier.wait()
        if login:
            return c.request("/api/auth/login", "POST", {"email":c.email,"senha":config["password"]}, fresh=True)
        return c.request(paths(c.plan)[route])
    results = []
    start = time.perf_counter()
    with futures.ThreadPoolExecutor(max_workers=width) as pool:
        for pos in range(0,len(clients),width):
            batch = clients[pos:pos+width]
            barrier = threading.Barrier(len(batch))
            fs = [pool.submit(send,c,barrier) for c in batch]
            results.extend(f.result() for f in fs)
    wall = time.perf_counter()-start
    after, pg_after = runtime(metric_port), pg_resource()
    times = sorted(r[2] for r in results)
    statuses = {}
    for status,*_ in results:
        statuses[str(status)] = statuses.get(str(status),0)+1
    pg = pg_stats()
    if repeat == 1 and width == 1:
        statements = json.loads(sql("""SELECT coalesce(json_agg(x),'[]') FROM
          (SELECT queryid::text id, calls, round(total_exec_time::numeric,3) exec_ms, query
           FROM pg_stat_statements WHERE dbid=(SELECT oid FROM pg_database WHERE datname=current_database())
           AND query NOT ILIKE '%pg_stat_statements%' AND query NOT ILIKE '%pg_stat_activity%'
           ORDER BY total_exec_time DESC LIMIT 5) x"""))
        with (out/"sql-consultas.jsonl").open("a") as f:
            f.write(json.dumps({"version":version,"route":route,"statements":statements},ensure_ascii=False)+"\n")
    emit({"stage":"measure","version":version,"route":route,"width":width,"round":repeat,
      "n":len(times),"p50_ms":statistics.median(times),"p95_ms":times[math.ceil(.95*len(times))-1],
      "rps":len(times)/wall,"statuses":statuses,"response_bytes":sum(len(r[1]) for r in results),
      "request_body_bytes":sum(r[3] for r in results),"pg":pg,
      "runtime_delta":{k:after[k]-before[k] for k in ("cpu_ms","allocated","gen0","gen1","gen2","commands","opens","sql_ms","open_ms")},
      "runtime_rss":after["rss"],"runtime_pending":after["pending"],
      "pg_delta":{k:pg_after[k]-pg_before[k] for k in ("cpu_us","rx","tx")},
      "pg_memory":pg_after["memory"],"pg_peak":pg_after["peak"],
      "connections_before":conn_before,"connections_after":connections()})
    if any(r[0]!=200 for r in results):
        raise RuntimeError(f"Respostas HTTP inesperadas em {version}/{route} {statuses}")

def normalized(payload):
    value=json.loads(payload)
    if isinstance(value,dict) and isinstance(value.get("data"),dict):
        value["data"].pop("tokenSimulacao",None)
    return value

def contracts(versions):
    specs={}
    for name,(_,_,_,clients) in versions.items():
        conn=http.client.HTTPConnection("127.0.0.1",clients[0].port,timeout=30)
        conn.request("GET","/swagger/v1/swagger.json")
        response=conn.getresponse()
        data=response.read(); conn.close()
        if response.status!=200: raise RuntimeError(f"OpenAPI {name} HTTP {response.status}")
        specs[name]=json.loads(data)
        (out/f"openapi-{name}.json").write_text(json.dumps(specs[name],ensure_ascii=False,indent=2)+"\n")
    differences=[]
    def walk(a,b,path):
        if isinstance(a,dict) and isinstance(b,dict):
            for key in sorted(set(a)|set(b)):
                if key not in a: differences.append({"path":path+"/"+key,"change":"added"})
                elif key not in b: differences.append({"path":path+"/"+key,"change":"removed"})
                else: walk(a[key],b[key],path+"/"+key)
        elif isinstance(a,list) and isinstance(b,list):
            if a!=b: differences.append({"path":path,"change":"changed"})
        elif a!=b: differences.append({"path":path,"change":"changed"})
    for section in ("paths","components","security"):
        walk(specs["baseline"].get(section,{}),specs["final"].get(section,{}),section)
    (out/"openapi-diff.json").write_text(json.dumps(differences,ensure_ascii=False,indent=2)+"\n")
    emit({"stage":"openapi","differences":len(differences)})

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("--baseline",type=Path,default=Path("/private/tmp/sp346-baseline"))
    args=parser.parse_args()
    assert lab["owned"]("container",lab["PG"]) and metrics_dll.exists()
    (out/"sql-consultas.jsonl").write_text("")
    emails=[f"sp346-bench-{i}@example.invalid" for i in (2,3,4)]+[f"sp343-bg-{i}@example.invalid" for i in range(1,10)]
    plans=[]
    for email in emails:
        plans.append(sql("""SELECT p."Id" FROM "PlanosBiblicosUsuario" p JOIN "Usuarios" u ON u."Id"=p."UsuarioId"
          WHERE u."Email"='%s' AND p."Ativo" """ % email))
    if not all(plans): raise RuntimeError("Planos sintéticos ausentes.")
    versions={}
    try:
        for name,directory in [("baseline",args.baseline),("final",root)]:
            p,log,port,metrics=launch(directory,name)
            versions[name]=(p,log,metrics,[Client(port,e,plan,i+1) for i,(e,plan) in enumerate(zip(emails,plans))])
        contracts(versions)
        for _,_,_,clients in versions.values():
            for c in clients: c.login()
        for route in paths(plans[0]):
            same=0
            for a,b in zip(versions["baseline"][3],versions["final"][3]):
                ra,rb=a.request(paths(a.plan)[route]),b.request(paths(b.plan)[route])
                if ra[0]!=200 or rb[0]!=200:
                    raise RuntimeError(f"Aquecimento {route} retornou {ra[0]}/{rb[0]}")
                same += normalized(ra[1]) == normalized(rb[1])
            emit({"stage":"equivalence","route":route,"equal":same,"total":len(plans)})
        for name in versions:
            for c in versions[name][3]:
                status,*_=c.request("/api/auth/login","POST",{"email":c.email,"senha":config["password"]},fresh=True)
                if status!=200: raise RuntimeError(f"Aquecimento de login {status}")
        for repeat in range(1,5):
            order=["baseline","final"] if repeat%2 else ["final","baseline"]
            for route in [*paths(plans[0]),"login"]:
                for width in (1,4,12):
                    for name in order:
                        _,_,metrics,clients=versions[name]
                        measure(name,clients,route,width,repeat,metrics,login=route=="login")
        # Confirmação e repetição em dois planos sintéticos equivalentes de um ano.
        for name,idx in [("baseline",3),("final",4)]:
            c=versions[name][3][idx]; base="/api/planos-biblicos/"+c.plan+"/calendario"
            sim=c.ok(base+"/simulacao")
            if not sim.get("tokenSimulacao"): raise RuntimeError("Simulação sem proposta.")
            first=c.request(base+"/reajustes","POST",{"tokenSimulacao":sim["tokenSimulacao"]})
            again=c.request(base+"/reajustes","POST",{"tokenSimulacao":sim["tokenSimulacao"]})
            equal=first[0]==again[0]==200 and normalized(first[1])==normalized(again[1])
            emit({"stage":"confirmation","version":name,"first_status":first[0],"repeat_status":again[0],
                  "first_ms":first[2],"repeat_ms":again[2],"idempotent":equal})
            if not equal: raise RuntimeError("Confirmação divergente.")
        # Falha do mesmo PostgreSQL, seguida de recuperação em ambas as versões.
        subprocess.run(["python3",str(root/"tools/benchmark/entrega-346-lab.py"),"stop-db"],check=True)
        try:
            for name in versions:
                c=versions[name][3][0]
                for route in ("me","dashboard"):
                    r=c.request(paths(c.plan)[route])
                    emit({"stage":"outage","version":name,"route":route,"status":r[0],"ms":r[2]})
        finally:
            subprocess.run(["python3",str(root/"tools/benchmark/entrega-346-lab.py"),"resume-db"],check=True)
        for name in versions:
            c=versions[name][3][0]; r=c.request("/api/auth/me")
            emit({"stage":"recovery","version":name,"status":r[0],"ms":r[2]})
    finally:
        for p,log,_,_ in versions.values():
            p.terminate()
            try: p.wait(timeout=15)
            except subprocess.TimeoutExpired: p.kill(); p.wait()
            log.close()

if __name__=="__main__":
    main()
