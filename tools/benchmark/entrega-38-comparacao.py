#!/usr/bin/env python3
"""Compara contratos da etapa 3 em uma base sintética única e descartável."""
import importlib.util
import json
from pathlib import Path
import statistics
import time

import argparse
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--initial", required=True)
parser.add_argument("--final", required=True)
parser.add_argument("--output", type=Path, required=True)
args = parser.parse_args()
root = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("lab", root / "tools/benchmark/entrega-37-lab.py")
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
lab = module.Lab(args.final)
# Diagnóstico de startup desabilitado nas duas versões.
create = lab.create
def quiet_create(name, *args):
    return create(name, *("STARTUP_DIAGNOSTICS=false" if x == "STARTUP_DIAGNOSTICS=true" else x for x in args))
lab.create = quiet_create

def quantiles(values):
    import math
    return {"p50": statistics.median(values), "p95": sorted(values)[math.ceil(len(values)*.95)-1], "max": max(values)}

def run():
    rows = []
    try:
        lab.setup()
        lab.create_api()
        lab.start_api()
        lab.seed_plan()
        seed = (root / "tools/benchmark/conteudos-344-seed.sql").read_text()
        lab.sql(seed.replace('TRUNCATE "Conteudos" CASCADE;', '').replace("sp344-admin@example.invalid",
                "sp37-admin@example.invalid").replace(":size", "24"))
        lab.sql('''INSERT INTO "Favoritos" ("Id","UsuarioId","ConteudoId","CriadoEm")
          SELECT md5('sp38-fav-'||i)::uuid,u."Id",md5('sp344-content-'||i)::uuid,now()
          FROM "Usuarios" u CROSS JOIN generate_series(1,6) i WHERE u."Email"='sp37-admin@example.invalid';''')
        lab.sql("""INSERT INTO "PlanosBiblicosUsuario"
          SELECT (jsonb_populate_record(NULL::"PlanosBiblicosUsuario",to_jsonb(p) || jsonb_build_object(
            'Id',md5('sp38-history')::uuid::text,'Ativo',false,'Status',5,
            'Nome','Plano histórico sintético','DuracaoDias',30,'DuracaoAnos',0,'DuracaoMeses',1,
            'DataInicio',(CURRENT_DATE-70)::text,'DataFimPrevista',(CURRENT_DATE-41)::text))).*
          FROM "PlanosBiblicosUsuario" p JOIN "Usuarios" u ON u."Id"=p."UsuarioId"
          WHERE u."Email"='sp37-admin@example.invalid' AND p."Ativo"=true;
          INSERT INTO "PlanosBiblicosDias" ("Id","PlanoBiblicoUsuarioId","DiaNumero","MesNumero","DataPrevista","LeiturasTexto","CriadoEm")
          SELECT md5('sp38-history-day-'||d)::uuid,md5('sp38-history')::uuid,d,1,CURRENT_DATE-71+d,
            'Leitura histórica '||d,now() FROM generate_series(1,30) d;""")
        lab.remove_api()
        for round_no in range(2):
            order = ("initial", "final") if round_no == 0 else ("final", "initial")
            for version in order:
                lab.publish = str(Path(args.final if version == "final" else args.initial).resolve())
                lab.create_api()
                ready = lab.start_api()
                start = time.perf_counter()
                cookies = lab.login()
                login = (time.perf_counter()-start)*1000
                status, body, _ = lab.request("GET", "/api/planos-biblicos/ativo", cookies=cookies)
                if status != 200: raise RuntimeError(f"Plano HTTP {status}")
                plan = json.loads(body)["data"]["id"]
                paths = {
                    "dashboard": ["/api/dashboard/me"],
                    "plano": ["/api/planos-biblicos/ativo", f"/api/planos-biblicos/{plan}/dias"]
                        if version == "initial" else ["/api/planos-biblicos/me/ativo/resumo"],
                    "cronograma": ["/api/planos-biblicos/ativo", f"/api/planos-biblicos/{plan}/dias"]
                        if version == "initial" else ["/api/planos-biblicos/me/ativo/cronograma"],
                    "historico": ["/api/planos-biblicos/me/historico"],
                    "atrasos": [f"/api/planos-biblicos/{plan}/calendario/atrasos"],
                    "simulacao": [f"/api/planos-biblicos/{plan}/calendario/simulacao"],
                    "conteudos": ["/api/conteudos?pagina=1&tamanhoPagina=12"],
                    "detalhe": ["/api/conteudos/sp344-item-000001"],
                    "favoritos": ["/api/favoritos"],
                    "formacoes": ["/api/conteudos?pagina=1&tamanhoPagina=12", "/api/categorias"],
                    "sessao": ["/api/auth/me"]
                }
                for journey, routes in paths.items():
                    lab.sql("SELECT pg_stat_statements_reset()")
                    samples = []
                    for _ in range(6):
                        t = time.perf_counter()
                        sizes = []
                        for path in routes:
                            code, _, size = lab.request("GET", path, cookies=cookies)
                            if code != 200: raise RuntimeError(f"{version} {journey} HTTP {code}")
                            sizes.append(size)
                        samples.append({"ms": (time.perf_counter()-t)*1000, "bytes": sum(sizes)})
                    sql = int(lab.sql("""SELECT coalesce(sum(calls),0) FROM pg_stat_statements
                      WHERE dbid=(SELECT oid FROM pg_database WHERE datname=current_database())
                      AND query NOT LIKE '%pg_stat%'"""))
                    rows.append({"round": round_no+1, "version": version, "journey": journey,
                                 "requests": len(routes), "sql_calls": sql, "latency_ms": quantiles([s["ms"] for s in samples]),
                                 "body_bytes": statistics.median(s["bytes"] for s in samples), "samples": samples})
                rows.append({"round": round_no+1, "version": version, "journey": "startup",
                             "ready_ms": ready, "login_ms": login, "resources": lab.stats()})
                lab.remove_api()
        return rows
    finally:
        lab.clean()

args.output.write_text(json.dumps(run(), indent=2)+"\n")
