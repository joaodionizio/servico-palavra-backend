#!/usr/bin/env python3
"""Verifica indisponibilidade e revogação apenas no laboratório descartável."""
import importlib.util
import json
from pathlib import Path
import subprocess
import time
import urllib.error

spec = importlib.util.spec_from_file_location("contratos", Path(__file__).with_name("entrega-36-contratos.py"))
contratos = importlib.util.module_from_spec(spec)
spec.loader.exec_module(contratos)

def status(request, path):
    try:
        return 200, request(path)[0]
    except urllib.error.HTTPError as error:
        return error.code, None

def main():
    pg = contratos.PG
    assert contratos.docker("inspect", "--format", '{{index .Config.Labels "servico-palavra.task"}}', pg) == "entrega-3.5-local"
    request, _ = contratos.session(12)
    route = "/planos-biblicos/me/ativo/resumo"
    before = request(route)[0]["data"]
    try:
        contratos.docker("stop", "-t", "3", pg)
        unavailable = {p: status(request, p)[0] for p in (route, "/auth/me")}
    finally:
        contratos.docker("start", pg)
        for _ in range(60):
            ready = subprocess.run(["docker", "exec", pg, "pg_isready", "-U", "sp35lab", "-d", "sp35lab"],
                stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            if ready.returncode == 0: break
            time.sleep(.5)
        else: raise RuntimeError("PostgreSQL local não voltou.")
    after = request(route)[0]["data"]
    session_after = status(request, "/auth/me")[0]
    contratos.sql("""UPDATE "Usuarios" SET "SecurityStamp"=gen_random_uuid()::text
        WHERE "Email"='sp35-user-12@example.invalid'""")
    revoked = status(request, route)[0]
    result = {"unavailable": unavailable, "session_after_resume": session_after,
        "same_plan": before["plano"]["id"] == after["plano"]["id"],
        "same_progress": before["diasConcluidos"] == after["diasConcluidos"],
        "same_next": before["proximaLeitura"]["id"] == after["proximaLeitura"]["id"],
        "revoked_status": revoked}
    assert all(v == 503 for v in unavailable.values()), result
    assert session_after == 200 and revoked == 401 and all(result[k] for k in ("same_plan", "same_progress", "same_next")), result
    (contratos.OUT/"integracao-indisponibilidade.json").write_text(json.dumps(result, indent=2)+"\n")

if __name__ == "__main__": main()
