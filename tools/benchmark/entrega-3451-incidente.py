#!/usr/bin/env python3
"""Reproduz a rajada pública por proxy TCP em banco descartável próprio."""
import concurrent.futures
import http.client
import json
import os
from pathlib import Path
import runpy
import shutil
import statistics
import tempfile
import threading
import time

h = runpy.run_path(str(Path(__file__).with_name("entrega-3451-bench.py")))
run, sql, emit, config, lab = (h[k] for k in ("run","sql","emit","config","lab"))
label = "entrega-3.4.5.1"
proxy, api = lab+"-proxy", lab+"-proxy-api"
db = "sp3451proxy"
def exists(name):
    import subprocess
    return subprocess.run(["docker","container","inspect",name], capture_output=True).returncode == 0
def remove(name):
    if exists(name):
        assert run("docker","inspect","--format",'{{ index .Config.Labels "servico-palavra.task" }}',name) == label
        run("docker","rm","-f",name)
def request(port):
    c = http.client.HTTPConnection("127.0.0.1", port, timeout=90)
    start = time.perf_counter()
    try:
        c.request("GET","/api/conteudos")
        response = c.getresponse()
        body = response.read()
        return response.status, (time.perf_counter()-start)*1000, len(body)
    except (OSError,http.client.HTTPException):
        return 0, (time.perf_counter()-start)*1000, 0
    finally:
        c.close()
def burst(port):
    results = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=24) as executor:
        for start in range(0,105,24):
            width = min(24,105-start)
            barrier = threading.Barrier(width)
            def send():
                barrier.wait()
                return request(port)
            results.extend(f.result() for f in [executor.submit(send) for _ in range(width)])
    return results
def dbsql(statement):
    return run("docker","exec","-i",lab+"-pg","psql","-X","-qAt","-v","ON_ERROR_STOP=1",
               "-U","sp3451lab","-d",db,input=statement)

assert not exists(proxy) and not exists(api)
assert sql(f"SELECT count(*) FROM pg_database WHERE datname='{db}'") == "0"
created = False
with tempfile.TemporaryDirectory(prefix="sp3451-proxy-", dir="/private/tmp") as tmp:
    shutil.copy(Path(__file__).with_name("entrega-3451-proxy.py"), Path(tmp)/"proxy.py")
    try:
        sql(f"CREATE DATABASE {db}")
        created = True
        run("docker","run","--pull=never","--platform","linux/arm64","-d","--name",proxy,
            "--label","servico-palavra.task="+label,"--network",lab,"--network-alias","probe-proxy",
            "--mount","type=bind,source="+tmp+",target=/probe,readonly","python:3.12-alpine","python","/probe/proxy.py")
        env = {"ASPNETCORE_ENVIRONMENT":"Development","ASPNETCORE_URLS":"http://+:8080",
            "DATABASE_PROVIDER":"postgresql","Maintenance__Mode":"open","RENDER":"false",
            "ConnectionStrings__DefaultConnection":f"Host=probe-proxy;Database={db};Username=sp3451lab;SSL Mode=Disable",
            "Email__PasswordReset__Enabled":"false","Email__PasswordReset__Queue__HmacKey":config["key"],
            "INITIAL_ADMIN_EMAIL":"sp344-admin@example.invalid","INITIAL_ADMIN_PASSWORD":config["password"],
            "INITIAL_ADMIN_NAME":"Synthetic administrator"}
        with tempfile.NamedTemporaryFile(mode="w",dir="/private/tmp",delete=False) as f:
            for k,v in env.items():
                f.write(k+"="+v+"\n")
            fname=f.name
        try:
            run("docker","run","--pull=never","--platform","linux/arm64","-d","--name",api,
                "--label","servico-palavra.task="+label,"--network",lab,"--cpus","0.1","--memory","512m",
                "--mount","type=bind,source=/private/tmp/sp3451-runtime/api,target=/app,readonly",
                "--env-file",fname,"-p","127.0.0.1::8080","--entrypoint","dotnet",
                "mcr.microsoft.com/dotnet/aspnet:10.0.16","/app/ServicoPalavra.Api.dll")
        finally:
            os.unlink(fname)
        port = int(run("docker","port",api,"8080/tcp").rsplit(":",1)[1])
        for _ in range(240):
            c = http.client.HTTPConnection("127.0.0.1",port,timeout=2)
            try:
                c.request("GET","/health")
                r=c.getresponse()
                r.read()
                if r.status == 200:
                    break
            except (OSError,http.client.HTTPException):
                time.sleep(.5)
            finally:
                c.close()
        else:
            raise RuntimeError("API do ensaio de proxy indisponível.")
        seed=Path(__file__).with_name("conteudos-344-seed.sql").read_text().replace(":size","25")
        dbsql(seed)
        for mode in ("original","tuned"):
            if mode == "tuned":
                (Path(tmp)/"tuned").touch()
                time.sleep(65)
            results=burst(port)
            times=sorted(x[1] for x in results)
            emit({"stage":"public_proxy_burst","mode":mode,"n":len(results),"p50_ms":statistics.median(times),
                  "p95_ms":times[99],"max_ms":max(times),"bytes":sum(x[2] for x in results),
                  "statuses":{str(s):sum(x[0]==s for x in results) for s in set(x[0] for x in results)}})
    finally:
        remove(api)
        remove(proxy)
        if created:
            sql(f"DROP DATABASE {db} WITH (FORCE)")
