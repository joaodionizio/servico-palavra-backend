#!/usr/bin/env python3
"""Falhas controladas exclusivamente no PostgreSQL descartável da 3.4.5.1."""
import argparse
import concurrent.futures
import copy
import json
from pathlib import Path
import runpy
import subprocess
import time

parser=argparse.ArgumentParser()
parser.add_argument("--combined", action="store_true")
args=parser.parse_args()

helpers = runpy.run_path(str(Path(__file__).with_name("entrega-3451-bench.py")))
config, lab = helpers["config"], helpers["lab"]
run, sql, emit, Client = (helpers[k] for k in ("run", "sql", "emit", "Client"))
pg = lab+"-pg"
client = Client(0)
client.login()
path = "/api/dashboard/me"
client.ok("api", path)
initial = copy.deepcopy(client.cookies)

def probe(variant="api", target=client):
    status, _, ms = target.request(variant, path)
    return {"status":status, "ms":ms, "session_cookie": "__Host-ServicoPalavra" in target.cookies}
def recovery():
    results = []
    for _ in range(30):
        r = probe()
        results.append(r)
        if r["status"] == 200:
            return results
        time.sleep(.3)
    return results
def clone():
    c = Client(0)
    c.cookies = copy.deepcopy(initial)
    return c
def lock_users():
    p = subprocess.Popen(["docker","exec","-i",pg,"psql","-X","-qAt","-v","ON_ERROR_STOP=1",
        "-U","sp3451lab","-d","sp3451lab"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
        stderr=subprocess.PIPE, text=True)
    p.stdin.write('BEGIN; LOCK TABLE "Usuarios" IN ACCESS EXCLUSIVE MODE; SELECT \'locked\';\n')
    p.stdin.flush()
    if p.stdout.readline().strip() != "locked":
        raise RuntimeError("Não foi possível obter o lock de laboratório.")
    return p
def unlock(p):
    try:
        p.communicate("ROLLBACK;\n\\q\n", timeout=10)
    except subprocess.TimeoutExpired:
        p.kill()
        p.wait()
def wait_blocked(app, timeout=2, minimum=1):
    end = time.monotonic()+timeout
    while time.monotonic()<end:
        n = int(sql(f"SELECT count(*) FROM pg_stat_activity WHERE application_name='sp3451-{app}' AND wait_event_type='Lock'"))
        if n >= minimum:
            return n
        time.sleep(.05)
    return 0

# Encerramento deliberado de conexões existentes.
killed = int(sql("""SELECT count(*) FROM (SELECT pg_terminate_backend(pid) FROM pg_stat_activity
    WHERE application_name='sp3451-api' AND pid<>pg_backend_pid()) x"""))
first = probe()
emit({"stage":"terminate_connections","terminated":killed,"first":first,"recovery":recovery()})

# Cancelamento de comando bloqueado após a autenticação iniciar.
lock = lock_users()
try:
    with concurrent.futures.ThreadPoolExecutor(max_workers=1) as ex:
        future = ex.submit(probe, "api", clone())
        blocked = wait_blocked("api", 5)
        canceled = int(sql("""SELECT count(*) FROM (SELECT pg_cancel_backend(pid) FROM pg_stat_activity
            WHERE application_name='sp3451-api' AND wait_event_type='Lock') x"""))
        result = future.result(timeout=35)
finally:
    unlock(lock)
emit({"stage":"cancel_query","blocked":blocked,"canceled":canceled,"response":result,"recovery":recovery()})

if args.combined:
    # Concorrência conjunta de pool e comandos bloqueados.
    client.ok("pool", path)
    lock = lock_users()
    try:
        with concurrent.futures.ThreadPoolExecutor(max_workers=6) as ex:
            fs = [ex.submit(probe, "pool", clone()) for _ in range(6)]
            blocked = wait_blocked("pool", 2)
            responses = [f.result(timeout=15) for f in fs]
    finally:
        unlock(lock)
    emit({"stage":"pool_and_command_timeout","blocked":blocked,"responses":responses,"recovery":recovery()})
    emit({"stage":"pool_recovered","response":probe("pool")})

else:
    # Ocupação das duas conexões, seguida de uma abertura adicional.
    warm = []
    for _ in range(10):
        status, _, _ = client.request("pool", path)
        warm.append(status)
        if status == 200:
            break
        time.sleep(.2)
    if warm[-1] != 200:
        raise RuntimeError("O pool não recuperou antes do ensaio.")
    emit({"stage":"pool_warm_recovery","statuses":warm})
    with concurrent.futures.ThreadPoolExecutor(max_workers=2) as ex:
        lock = lock_users()
        try:
            fs = [ex.submit(probe, "pool", clone()) for _ in range(2)]
            blocked = wait_blocked("pool", 2, minimum=2)
            saturated = probe("pool", clone())
        finally:
            unlock(lock)
        held = [f.result(timeout=15) for f in fs]
    emit({"stage":"pool_saturation","blocked":blocked,"response":saturated,"released":held,"recovery":recovery()})

    # Um comando bloqueado excede o timeout de três segundos do laboratório.
    lock = lock_users()
    try:
        with concurrent.futures.ThreadPoolExecutor(max_workers=1) as ex:
            future = ex.submit(probe, "pool", clone())
            blocked = wait_blocked("pool", 2)
            timed_out = future.result(timeout=10)
    finally:
        unlock(lock)
    emit({"stage":"command_timeout","blocked":blocked,"response":timed_out,"recovery":recovery()})

# Pausa temporária do servidor e timeout do cliente HTTP.
run("docker","pause",pg)
try:
    status, _, ms = client.request("api", path, timeout=1)
    time.sleep(.5)
finally:
    run("docker","unpause",pg)
emit({"stage":"temporary_pause","status":status,"ms":ms,"recovery":recovery()})

# Parada e reinicialização do PostgreSQL com o mesmo volume descartável.
run("docker","stop","-t","3",pg)
try:
    unavailable = probe()
finally:
    run("docker","start",pg)
start = time.monotonic()
for _ in range(120):
    r = subprocess.run(["docker","exec",pg,"pg_isready","-U","sp3451lab","-d","sp3451lab"], capture_output=True)
    if r.returncode == 0:
        break
    time.sleep(.5)
emit({"stage":"postgres_restart","unavailable":unavailable,"ready_ms":(time.monotonic()-start)*1000,
      "recovery":recovery()})

# A revogação é testada ao final, com a sessão original.
sql("""UPDATE "Usuarios" SET "SecurityStamp"=gen_random_uuid()::text
    WHERE "Email"='sp3451-admin@example.invalid'""")
emit({"stage":"revocation","response":probe()})
