#!/usr/bin/env python3
"""Substitui apenas as APIs descartáveis pela compilação local em revisão."""
import http.client
import json
import os
from pathlib import Path
import secrets
import shutil
import subprocess
import tempfile
import time

root=Path(__file__).resolve().parents[2]
private=Path("/private/tmp/sp3451-private.json")
config=json.loads(private.read_text())
lab=config["lab"]
label="entrega-3.4.5.1"
def run(*args):
    r=subprocess.run(args,text=True,capture_output=True)
    if r.returncode:
        raise RuntimeError(f"{args[0]} {args[1]} falhou: {r.stderr[-400:]}")
    return r.stdout.strip()
fixed=Path("/private/tmp/sp3451-runtime/fixed-final")
if fixed.exists():
    raise RuntimeError("Diretório temporário já existe.")
shutil.copytree(root/"src/ServicoPalavra.Api/bin/Release/net10.0",fixed)
for variant in ("api","pool"):
    name=lab+"-"+variant
    assert run("docker","inspect","--format",'{{ index .Config.Labels "servico-palavra.task" }}',name)==label
    run("docker","rm","-f",name)
    env={"ASPNETCORE_ENVIRONMENT":"Development","ASPNETCORE_URLS":"http://+:8080",
        "DATABASE_PROVIDER":"postgresql","Maintenance__Mode":"open","RENDER":"true",
        "ConnectionStrings__DefaultConnection":"Host=db;Database=sp3451lab;Username=sp3451lab;SSL Mode=Disable;Application Name=sp3451-"+variant+
          (";Maximum Pool Size=2;Timeout=1;Command Timeout=3" if variant=="pool" else ""),
        "TrustedClientIdentity__Mode":"required","TRUSTED_CLIENT_IDENTITY_KEY":config["key"],
        "Email__PasswordReset__Enabled":"false","Email__PasswordReset__Queue__HmacKey":secrets.token_hex(32),
        "INITIAL_ADMIN_EMAIL":"sp3451-admin@example.invalid","INITIAL_ADMIN_PASSWORD":config["password"],
        "INITIAL_ADMIN_NAME":"Synthetic administrator","DOTNET_STARTUP_HOOKS":"/metrics/Metrics.dll"}
    with tempfile.NamedTemporaryFile(mode="w",dir="/private/tmp",delete=False) as f:
        for k,v in env.items():
            f.write(k+"="+v+"\n")
        fname=f.name
    try:
        run("docker","run","--pull=never","--platform","linux/arm64","-d","--name",name,
            "--label","servico-palavra.task="+label,"--network",lab,"--cpus","0.1","--memory","512m",
            "--memory-swap","512m","--mount","type=bind,source="+str(fixed)+",target=/app,readonly",
            "--mount","type=bind,source=/private/tmp/sp3451-runtime/metrics,target=/metrics,readonly",
            "--env-file",fname,"-p","127.0.0.1::8080","-p","127.0.0.1::9099","--entrypoint","dotnet",
            "mcr.microsoft.com/dotnet/aspnet:10.0.16","/app/ServicoPalavra.Api.dll")
    finally:
        os.unlink(fname)
    restarted=False
    for _ in range(360):
        state=run("docker","inspect","--format","{{.State.Status}}",name)
        if state == "exited":
            if restarted:
                raise RuntimeError("Bootstrap da API falhou novamente.")
            run("docker","start",name)
            restarted=True
            time.sleep(.5)
            continue
        for key,port in (("ports",8080),("metrics",9099)):
            config[key][variant]=int(run("docker","port",name,f"{port}/tcp").rsplit(":",1)[1])
        conn=http.client.HTTPConnection("127.0.0.1",config["ports"][variant],timeout=2)
        try:
            conn.request("GET","/health")
            response=conn.getresponse()
            response.read()
            if response.status==200:
                break
        except (OSError,http.client.HTTPException):
            time.sleep(.5)
        finally:
            conn.close()
    else:
        raise RuntimeError("API indisponível.")
private.write_text(json.dumps(config))
print("APIs locais em revisão prontas.")
