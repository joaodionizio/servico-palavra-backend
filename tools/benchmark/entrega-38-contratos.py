#!/usr/bin/env python3
"""Compara OpenAPI local e testa o artefato Linux AMD64 por emulação."""
import argparse
import hashlib
import importlib.util
import json
from pathlib import Path

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--initial", required=True)
parser.add_argument("--baseline", required=True)
parser.add_argument("--final", required=True)
parser.add_argument("--amd64", required=True)
parser.add_argument("--output", type=Path, required=True)
args = parser.parse_args()
spec = importlib.util.spec_from_file_location("lab", Path(__file__).with_name("entrega-37-lab.py"))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
lab = module.Lab(args.final)
create = lab.create
mode = "openapi"


def configure(name, *options):
    options = tuple("ASPNETCORE_ENVIRONMENT=Development" if x == "ASPNETCORE_ENVIRONMENT=Staging"
                    else "STARTUP_DIAGNOSTICS=false" if x == "STARTUP_DIAGNOSTICS=true" else x
                    for x in options)
    if mode == "amd64" and name == lab.api:
        options = (*options[:-1], "--platform", "linux/amd64", "servico-palavra:sp2511-rollback")
    create(name, *options)


def digest(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True, separators=(",", ":")).encode()).hexdigest()


def difference(before, after):
    return {"added": sorted(after.keys()-before.keys()), "removed": sorted(before.keys()-after.keys()),
            "changed": sorted(k for k in before.keys() & after.keys() if before[k] != after[k])}


lab.create = configure
try:
    lab.setup()
    documents = {}
    for version, path in (("initial", args.initial), ("baseline", args.baseline), ("final", args.final)):
        lab.publish = str(Path(path).resolve())
        lab.create_api()
        lab.start_api()
        status, body, _ = lab.request("GET", "/swagger/v1/swagger.json")
        if status != 200:
            raise RuntimeError(f"OpenAPI {version} HTTP {status}")
        document = json.loads(body)
        documents[version] = {"paths": document["paths"], "schemas": document["components"]["schemas"]}
        lab.remove_api()
    result = {"openapi": {v: {"paths": len(d["paths"]), "schemas": len(d["schemas"]), "sha256": digest(d)}
                         for v, d in documents.items()},
              "differences": {pair: {part: difference(documents[a][part], documents[b][part])
                                     for part in ("paths", "schemas")}
                              for pair, a, b in (("initial-final", "initial", "final"),
                                                  ("baseline-final", "baseline", "final"))}}
    mode = "amd64"
    lab.publish = str(Path(args.amd64).resolve())
    lab.create_api()
    ready = lab.start_api()
    cookies = lab.login()
    checks = {}
    for path in ("/api/auth/me", "/api/dashboard/me", "/api/planos-biblicos/me/ativo/resumo"):
        status, _, _ = lab.request("GET", path, cookies=cookies)
        if status != 200:
            raise RuntimeError(f"AMD64 {path} HTTP {status}")
        checks[path] = status
    result["amd64_emulation"] = {"ready": True, "checks": checks, "performance_comparable": False}
    args.output.write_text(json.dumps(result, indent=2) + "\n")
finally:
    lab.clean()
