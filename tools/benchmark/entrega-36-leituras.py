#!/usr/bin/env python3
"""Mede leituras e calendário sem persistir o conteúdo das respostas."""
import importlib.util
import json
from pathlib import Path
import statistics
import time

spec = importlib.util.spec_from_file_location("contratos", Path(__file__).with_name("entrega-36-contratos.py"))
contratos = importlib.util.module_from_spec(spec)
spec.loader.exec_module(contratos)

def main():
    assert contratos.docker("inspect", "--format", '{{index .Config.Labels "servico-palavra.task"}}', contratos.PG) == "entrega-3.5-local"
    request, _ = contratos.session(11)
    plan = request("/planos-biblicos/ativo")[0]["data"]["id"]
    base = f"/planos-biblicos/{plan}"
    journeys = {"detalhe-plano": [base], "dias-leitura": [base + "/dias"],
        "atrasos": [base + "/calendario/atrasos"],
        "simulacao-voluntaria": [base + "/calendario/simulacao"]}
    results = []
    for name, paths in journeys.items():
        contratos.sql("SELECT pg_stat_statements_reset()")
        samples = []
        for _ in range(12):
            start = time.perf_counter()
            stats = [request(path)[1] for path in paths]
            samples.append({"ms": (time.perf_counter()-start)*1000,
                "requests": len(stats), "wire_bytes": sum(s["wire_bytes"] for s in stats),
                "body_bytes": sum(s["body_bytes"] for s in stats)})
        sql = json.loads(contratos.sql("""SELECT json_build_object('calls',coalesce(sum(calls),0),
            'exec_ms',coalesce(sum(total_exec_time),0),'rows',coalesce(sum(rows),0))
            FROM pg_stat_statements WHERE dbid=(SELECT oid FROM pg_database WHERE datname=current_database())
            AND query NOT LIKE '%pg_stat%'"""))
        results.append({"journey": name, "paths": paths, "samples": samples, "sql": sql,
            "p50_ms": statistics.median(s["ms"] for s in samples),
            "p95_ms": contratos.percentile([s["ms"] for s in samples], .95)})
    (contratos.OUT / "leituras-calendario.json").write_text(json.dumps(results, indent=2)+"\n")

if __name__ == "__main__": main()
