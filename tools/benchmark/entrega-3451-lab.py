#!/usr/bin/env python3
"""Cria ou remove exclusivamente o laboratório PostgreSQL descartável da 3.4.5.1."""
import argparse
import json
import os
from pathlib import Path
import secrets
import subprocess
import tempfile
import time
import http.client

ROOT = Path(__file__).resolve().parents[2]
LAB = "sp3451-lab-20261224"
LABEL = "entrega-3.4.5.1"
VOLUME = LAB + "-volume"
PRIVATE = Path("/private/tmp/sp3451-private.json")
IMAGE = "mcr.microsoft.com/dotnet/aspnet:10.0.16"
NAMES = [LAB + "-" + name for name in ("api", "separate", "pool", "pg")]

def run(*args):
    r = subprocess.run(args, text=True, capture_output=True)
    if r.returncode:
        raise RuntimeError(f"{args[0]} {args[1]} falhou: {r.stderr[-400:]}")
    return r.stdout.strip()

def exists(*args):
    return subprocess.run(args, capture_output=True).returncode == 0

def label(kind, name):
    template = '{{ index .Config.Labels "servico-palavra.task" }}' if kind == "container" else '{{ index .Labels "servico-palavra.task" }}'
    return run("docker", kind, "inspect", "--format", template, name)

def port(name, number):
    return int(run("docker", "port", name, f"{number}/tcp").rsplit(":", 1)[1])

def clean():
    for kind, name in [("network", LAB), ("volume", VOLUME)] + [("container", n) for n in NAMES]:
        if exists("docker", kind, "inspect", name) and label(kind, name) != LABEL:
            raise RuntimeError("Rótulo inesperado em " + name)
    if exists("docker", "network", "inspect", LAB):
        members = json.loads(run("docker", "network", "inspect", "--format", "{{json .Containers}}", LAB))
        if any(v["Name"] not in NAMES for v in members.values()):
            raise RuntimeError("Rede contém contêiner externo.")
    for n in NAMES:
        if exists("docker", "container", "inspect", n):
            run("docker", "rm", "-f", n)
    if exists("docker", "network", "inspect", LAB):
        run("docker", "network", "rm", LAB)
    if exists("docker", "volume", "inspect", VOLUME):
        if run("docker", "ps", "-aq", "--filter", "volume=" + VOLUME):
            raise RuntimeError("Volume ainda em uso.")
        run("docker", "volume", "rm", VOLUME)
    PRIVATE.unlink(missing_ok=True)

def create():
    if PRIVATE.exists() or any(exists("docker", kind, "inspect", name)
        for kind, name in [("network", LAB), ("volume", VOLUME)] + [("container", n) for n in NAMES]):
        raise RuntimeError("Nome ou configuração privada já existente.")
    key, password = secrets.token_hex(32), "A9!" + secrets.token_hex(20)
    run("docker", "network", "create", "--label", "servico-palavra.task=" + LABEL, LAB)
    run("docker", "volume", "create", "--label", "servico-palavra.task=" + LABEL, VOLUME)
    run("docker", "run", "--pull=never", "-d", "--name", LAB+"-pg", "--label", "servico-palavra.task="+LABEL,
        "--network", LAB, "--network-alias", "db", "--mount", "type=volume,source="+VOLUME+",target=/var/lib/postgresql",
        "--memory", "1024m", "--cpus", "1", "-e", "POSTGRES_DB=sp3451lab", "-e", "POSTGRES_USER=sp3451lab",
        "-e", "POSTGRES_HOST_AUTH_METHOD=trust", "postgres:18", "-c", "shared_preload_libraries=pg_stat_statements",
        "-c", "pg_stat_statements.track=all", "-c", "track_io_timing=on")
    for _ in range(120):
        if exists("docker", "exec", LAB+"-pg", "pg_isready", "-U", "sp3451lab", "-d", "sp3451lab"):
            break
        time.sleep(.5)
    else:
        raise RuntimeError("PostgreSQL indisponível.")
    run("docker", "exec", LAB+"-pg", "psql", "-U", "sp3451lab", "-d", "sp3451lab", "-c", "CREATE EXTENSION pg_stat_statements")
    config = {"key": key, "password": password, "lab": LAB, "ports": {}, "metrics": {}}
    for variant, app in [("api", Path("/private/tmp/sp3451-runtime/api")),
                         ("separate", Path("/private/tmp/sp3451-runtime/separate")),
                         ("pool", Path("/private/tmp/sp3451-runtime/api"))]:
        env = {"ASPNETCORE_ENVIRONMENT":"Development", "ASPNETCORE_URLS":"http://+:8080",
            "DATABASE_PROVIDER":"postgresql", "Maintenance__Mode":"open", "RENDER":"true",
            "ConnectionStrings__DefaultConnection": "Host=db;Database=sp3451lab;Username=sp3451lab;SSL Mode=Disable;Application Name=sp3451-"+variant+
               (";Maximum Pool Size=2;Timeout=1;Command Timeout=3" if variant == "pool" else ""),
            "TrustedClientIdentity__Mode":"required", "TRUSTED_CLIENT_IDENTITY_KEY":key,
            "Email__PasswordReset__Enabled":"false", "Email__PasswordReset__Queue__HmacKey":secrets.token_hex(32),
            "INITIAL_ADMIN_EMAIL":"sp3451-admin@example.invalid", "INITIAL_ADMIN_PASSWORD":password,
            "INITIAL_ADMIN_NAME":"Synthetic administrator", "DOTNET_STARTUP_HOOKS":"/metrics/Metrics.dll"}
        with tempfile.NamedTemporaryFile(mode="w", dir="/private/tmp", delete=False) as f:
            for k, v in env.items():
                f.write(k+"="+v+"\n")
            fname = f.name
        try:
            run("docker", "run", "--pull=never", "--platform", "linux/arm64", "-d", "--name", LAB+"-"+variant,
                "--label", "servico-palavra.task="+LABEL, "--network", LAB, "--cpus", "0.1", "--memory", "512m",
                "--memory-swap", "512m", "--mount", "type=bind,source="+str(app)+",target=/app,readonly",
                "--mount", "type=bind,source="+str(Path("/private/tmp/sp3451-runtime/metrics"))+",target=/metrics,readonly",
                "--env-file", fname, "-p", "127.0.0.1::8080", "-p", "127.0.0.1::9099",
                "--entrypoint", "dotnet", IMAGE, "/app/ServicoPalavra.Api.dll")
        finally:
            os.unlink(fname)
        restarted = False
        for _ in range(360):
            name = LAB+"-"+variant
            state = run("docker", "inspect", "--format", "{{.State.Status}}", name)
            if state == "exited":
                if restarted:
                    raise RuntimeError("Bootstrap da API falhou novamente: "+variant)
                run("docker", "start", name)
                restarted = True
                time.sleep(.5)
                continue
            config["ports"][variant] = port(name, 8080)
            config["metrics"][variant] = port(name, 9099)
            conn = http.client.HTTPConnection("127.0.0.1", config["ports"][variant], timeout=3)
            try:
                conn.request("GET", "/health")
                response = conn.getresponse()
                response.read()
                if response.status == 200:
                    break
            except (OSError, http.client.HTTPException):
                time.sleep(.5)
            finally:
                conn.close()
        else:
            raise RuntimeError("API indisponível: "+variant)
    with os.fdopen(os.open(PRIVATE, os.O_WRONLY|os.O_CREAT|os.O_EXCL, 0o600), "w") as f:
        json.dump(config, f)
    print("Laboratório isolado pronto.")

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("action", choices=("create", "clean"))
    args = parser.parse_args()
    create() if args.action == "create" else clean()
