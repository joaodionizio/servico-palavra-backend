#!/usr/bin/env python3
"""Reavalia rajadas da 3.1 com a cota local de 0,1 CPU e 512 MiB."""
import argparse
import concurrent.futures
import http.client
import json
import math
import os
from pathlib import Path
import secrets
import statistics
import subprocess
import tempfile
import threading
import time
import uuid

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--before", type=Path, required=True)
parser.add_argument("--after", type=Path, required=True)
parser.add_argument("--postgres-container", required=True)
parser.add_argument("--runtime-image", default="mcr.microsoft.com/dotnet/aspnet:10.0.16")
parser.add_argument("--platform", default="linux/arm64", choices=("linux/arm64", "linux/amd64"))
args = parser.parse_args()
suffix = uuid.uuid4().hex[:10]
network = "sp344-net-" + suffix
database = "sp344bursts"
key = secrets.token_hex(32)
password = "A9!" + secrets.token_hex(20)
container = None
connected = False
created_network = False
created_database = False


def run(*command, input=None, check=True):
    result = subprocess.run(command, input=input, text=True, capture_output=True)
    if check and result.returncode:
        raise RuntimeError(f"Falha em {command[0]} {command[1]} (código {result.returncode}).")
    return result.stdout.strip()


def sql(statement, db=database):
    return run("docker", "exec", "-i", args.postgres_container, "psql", "-X", "-qAt",
               "-v", "ON_ERROR_STOP=1", "-U", "sp344lab", "-d", db, input=statement)


def request(port, index, path="/api/conteudos"):
    # A rota pública aceita acesso anônimo direto. A janela de rate limiting é respeitada.
    connection = http.client.HTTPConnection("127.0.0.1", port, timeout=90)
    started = time.perf_counter()
    try:
        connection.request("GET", path)
        response = connection.getresponse()
        body = response.read()
        return response.status, (time.perf_counter() - started) * 1000, len(body)
    finally:
        connection.close()


def metrics():
    values = run("docker", "exec", container, "sh", "-c",
                 "cat /sys/fs/cgroup/cpu.stat /sys/fs/cgroup/memory.current").splitlines()
    cpu = next(int(line.split()[1]) for line in values if line.startswith("usage_usec "))
    return cpu / 1_000_000, int(values[-1])


def load(port, profile):
    if profile == "paced":
        result = []
        for index in range(105):
            if index:
                time.sleep(0.175)
            result.append(request(port, index))
        return result
    result = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=24) as executor:
        for start in range(0, 105, 24):
            width = min(24, 105 - start)
            barrier = threading.Barrier(width)
            def send(index):
                barrier.wait(timeout=30)
                return request(port, index)
            futures = [executor.submit(send, start + i) for i in range(width)]
            result.extend(f.result() for f in futures)
    return result


try:
    label = run("docker", "inspect", "--format",
                '{{ index .Config.Labels "servico-palavra.task" }}', args.postgres_container)
    if label != "entrega-3.4.4":
        raise RuntimeError("O PostgreSQL deve pertencer à Entrega 3.4.4.")
    run("docker", "image", "inspect", args.runtime_image)
    run("docker", "network", "create", network)
    created_network = True
    run("docker", "network", "connect", "--alias", "sp344-db", network, args.postgres_container)
    connected = True
    sql(f"CREATE DATABASE {database} OWNER sp344lab", "postgres")
    created_database = True
    with tempfile.TemporaryDirectory(prefix="sp344-rajadas-", dir="/private/tmp") as temporary:
        envfile = Path(temporary) / "environment"
        envfile.write_text("\n".join([
            "ASPNETCORE_ENVIRONMENT=Development", "ASPNETCORE_URLS=http://+:8080",
            "DATABASE_PROVIDER=postgresql", "Maintenance__Mode=open", "RENDER=true",
            f"ConnectionStrings__DefaultConnection=Host=sp344-db;Port=5432;Database={database};Username=sp344lab;SSL Mode=Disable",
            "TrustedClientIdentity__Mode=required", f"TRUSTED_CLIENT_IDENTITY_KEY={key}",
            "Email__PasswordReset__Enabled=false", f"Email__PasswordReset__Queue__HmacKey={secrets.token_hex(32)}",
            "INITIAL_ADMIN_EMAIL=sp344-admin@example.invalid", f"INITIAL_ADMIN_PASSWORD={password}",
            "INITIAL_ADMIN_NAME=Synthetic administrator", "DOTNET_CLI_TELEMETRY_OPTOUT=1",
        ]) + "\n")
        os.chmod(envfile, 0o600)
        seeded = False
        for repeat in (1, 2):
            versions = [("before", args.before), ("after", args.after)]
            if repeat == 2:
                versions.reverse()
            for version, directory in versions:
                container = "sp344-api-" + uuid.uuid4().hex[:10]
                run("docker", "run", "--pull=never", "--platform", args.platform, "--rm", "-d",
                    "--name", container, "--label", "servico-palavra.task=entrega-3.4.4",
                    "--network", network, "--cpus", "0.1", "--memory", "512m", "--memory-swap", "512m",
                    "--mount", f"type=bind,source={directory.resolve()},target=/app,readonly",
                    "--env-file", str(envfile), "-p", "127.0.0.1::8080", "--entrypoint", "dotnet",
                    args.runtime_image, "/app/ServicoPalavra.Api.dll")
                port = int(run("docker", "port", container, "8080/tcp").rsplit(":", 1)[1])
                for _ in range(360):
                    try:
                        if request(port, 0, "/health")[0] == 200:
                            break
                    except (OSError, http.client.HTTPException):
                        pass
                    time.sleep(0.5)
                else:
                    raise RuntimeError("A API limitada não ficou pronta.")
                if not seeded:
                    seed = (Path(__file__).parent / "conteudos-344-seed.sql").read_text().replace(":size", "25")
                    sql(seed)
                    seeded = True
                for _ in range(4):
                    request(port, 0)
                window_start = time.monotonic()
                for profile in ("burst", "paced"):
                    if profile == "paced":
                        # A política pública permite 120 requisições por minuto por endereço.
                        time.sleep(max(0, 65 - (time.monotonic() - window_start)))
                    cpu0, mem0 = metrics()
                    start = time.perf_counter()
                    results = load(port, profile)
                    wall = time.perf_counter() - start
                    cpu1, mem1 = metrics()
                    times = sorted(r[1] for r in results)
                    statuses = {}
                    for status, _, _ in results:
                        statuses[str(status)] = statuses.get(str(status), 0) + 1
                    print(json.dumps({"version": version, "repeat": repeat, "profile": profile,
                        "n": len(times), "p50_ms": statistics.median(times),
                        "p95_ms": times[math.ceil(len(times) * .95) - 1], "max_ms": max(times),
                        "stddev_ms": statistics.pstdev(times), "rps": len(times) / wall,
                        "cpu_seconds": cpu1 - cpu0, "memory_before": mem0, "memory_after": mem1,
                        "http_bytes": sum(r[2] for r in results), "statuses": statuses}), flush=True)
                    if statuses != {"200": len(times)}:
                        raise RuntimeError("Respostas inesperadas na carga limitada.")
                run("docker", "stop", "-t", "5", container)
                container = None
finally:
    if container:
        run("docker", "rm", "-f", container, check=False)
    if created_database:
        sql(f"DROP DATABASE {database} WITH (FORCE)", "postgres")
    if connected:
        run("docker", "network", "disconnect", network, args.postgres_container, check=False)
    if created_network:
        run("docker", "network", "rm", network, check=False)
