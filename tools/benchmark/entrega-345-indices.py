#!/usr/bin/env python3
"""Experimentos reversíveis de índices no PostgreSQL identificado da tarefa."""
import argparse
import json
from pathlib import Path
import re
import subprocess
import time

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--action", choices=("create", "drop", "plans", "writes"), required=True)
parser.add_argument("--variant", default="baseline")
parser.add_argument("--group", choices=("all", "contents", "dashboard", "trgm"), default="all")
parser.add_argument("--table", choices=("Conteudos", "PlanosBiblicosUsuario", "PlanosBiblicosDias",
                                        "Favoritos", "ProgressosConteudo"))
args = parser.parse_args()
private = json.loads(Path("/private/tmp/sp345-private.json").read_text())
pg = private["lab"] + "-pg"
def run(*command, input=None):
    result = subprocess.run(command, input=input, text=True, capture_output=True)
    if result.returncode:
        raise RuntimeError(result.stderr[-800:])
    return result.stdout.strip()
assert run("docker", "inspect", "--format", '{{ index .Config.Labels "servico-palavra.task" }}', pg) == "entrega-3.4.5"
def sql(statement):
    return run("docker", "exec", "-i", pg, "psql", "-X", "-qAt", "-v", "ON_ERROR_STOP=1",
               "-U", "sp345lab", "-d", "sp345lab", input=statement)
def emit(record):
    print(json.dumps(record, ensure_ascii=False), flush=True)

indexes = {
    "plans_user": '"PlanosBiblicosUsuario" ("UsuarioId", "Ativo", "Status")',
    "plans_history": '"PlanosBiblicosUsuario" ("UsuarioId", "CriadoEm")',
    "days_order": '"PlanosBiblicosDias" ("PlanoBiblicoUsuarioId", "DiaNumero", "Id")',
    "favorites_order": '"Favoritos" ("UsuarioId", "CriadoEm" DESC)',
    "progress_order": '"ProgressosConteudo" ("UsuarioId", (COALESCE("UltimoAcessoEm", "AtualizadoEm", "CriadoEm")) DESC)',
    "contents_order": '"Conteudos" ("Ordem", (COALESCE("PublicadoEm", "CriadoEm")) DESC, "Titulo", "Id") WHERE "Publicado"',
    "dashboard_contents": '"Conteudos" ((COALESCE("PublicadoEm", "CriadoEm")) DESC, "Titulo") WHERE "Publicado"',
}
trigrams = {f"trgm_{col.lower()}": f'"Conteudos" USING gin ("{col}" gin_trgm_ops)'
            for col in ("Titulo", "Resumo", "Descricao")}
selected = (indexes | trigrams) if args.group == "all" else {
    name: definition for name, definition in (indexes | trigrams).items()
    if (args.group == "contents" and name == "contents_order")
    or (args.group == "dashboard" and name == "dashboard_contents")
    or (args.group == "trgm" and name in trigrams)
}
if args.action == "create":
    if args.group in ("all", "trgm"):
        sql("CREATE EXTENSION IF NOT EXISTS pg_trgm")
    for name, definition in selected.items():
        start = time.perf_counter()
        sql(f'CREATE INDEX "sp345_{name}" ON {definition}')
        size = int(sql(f"""SELECT pg_relation_size('"sp345_{name}"')"""))
        emit({"stage": "index_create", "name": name, "bytes": size, "build_ms": (time.perf_counter()-start)*1000})
    sql("ANALYZE")
elif args.action == "drop":
    for name in selected:
        sql(f'DROP INDEX IF EXISTS "sp345_{name}"')
    if args.group in ("all", "trgm"):
        sql("DROP EXTENSION IF EXISTS pg_trgm")
elif args.action == "writes":
    # The transaction is rolled back. WAL and buffer costs are still observable.
    for table, col in (("Conteudos", "Titulo"), ("PlanosBiblicosUsuario", "Nome"),
                       ("PlanosBiblicosDias", "LeiturasTexto"), ("Favoritos", "CriadoEm"),
                       ("ProgressosConteudo", "UltimoAcessoEm")):
        if args.table and table != args.table:
            continue
        value = f'"{col}" || \'x\'' if col in ("Titulo", "Nome", "LeiturasTexto") else f'"{col}" + interval \'1 second\''
        for repeat in range(3):
            result = sql(f'''BEGIN;
              EXPLAIN (ANALYZE, BUFFERS, WAL, FORMAT JSON)
              UPDATE "{table}" SET "{col}"={value}
              WHERE "Id" IN (SELECT "Id" FROM "{table}" ORDER BY "Id" LIMIT 100);
              ROLLBACK;''')
            plan = json.loads(result)[0]
            emit({"stage": "write", "variant": args.variant, "table": table, "repeat": repeat,
                  "execution_ms": plan["Execution Time"], "plan": plan["Plan"]})
        sql(f'VACUUM (ANALYZE) "{table}"')
else:
    root = Path(__file__).resolve().parents[2]
    diagnostics = root / "docs/evidencias/entrega-3.4.5/diagnostico-baseline.jsonl"
    user = sql("""SELECT "Id" FROM "Usuarios" WHERE "Email"='sp345-admin@example.invalid'""")
    plan_id = sql(f"""SELECT "Id" FROM "PlanosBiblicosUsuario" WHERE "UsuarioId"='{user}' AND "Ativo" """)
    historical = sql(f"""SELECT "Id" FROM "PlanosBiblicosUsuario" WHERE "UsuarioId"='{user}' AND NOT "Ativo" LIMIT 1""")
    seen = set()
    for record in map(json.loads, diagnostics.read_text().splitlines()):
        route = record["route"]
        for statement in record["statements"]:
            query = statement["query"]
            key = (route, query) if 'LIKE $' in query or 'LIMIT $' in query else query
            if not query.startswith("SELECT") or key in seen:
                continue
            seen.add(key)
            try:
                types = json.loads(sql("PREPARE sp345_plan AS " + query + "; "
                  "SELECT coalesce(json_agg(t::text ORDER BY ord),'[]') FROM pg_prepared_statements, "
                  "LATERAL unnest(parameter_types) WITH ORDINALITY p(t,ord) WHERE name='sp345_plan';"))
                values = []
                for n, kind in enumerate(types, 1):
                    token = rf"\${n}(?![0-9])"
                    if kind == "uuid":
                        is_plan = re.search(r'p\."(?:Id|PlanoBiblicoUsuarioId)"\s*=\s*' + token, query)
                        value = historical if route == "historical_days" and is_plan else plan_id if is_plan else user
                        values.append("'" + value + "'::uuid")
                    elif kind in ("integer", "bigint", "smallint", "numeric"):
                        number = 1
                        if re.search(r"LIMIT\s*" + token, query):
                            number = 25 if route in ("contents", "deep", "rare", "broad") else 5
                        if re.search(r"OFFSET\s*" + token, query):
                            number = 19975 if route in ("deep", "broad") else 0
                        if '"Status" <>' in query:
                            number = 1
                        if re.search(r'p1\."Status"\s*=\s*' + token, query):
                            number = 3
                        values.append(str(number))
                    elif kind == "boolean":
                        values.append("true")
                    elif kind == "date":
                        values.append("CURRENT_DATE")
                    elif kind.startswith("timestamp"):
                        values.append("now()")
                    elif kind in ("text", "character varying"):
                        term = ("%Raro%" if route == "rare" else "%Formacao%") if "LIKE " in query else "1"
                        values.append("'" + term + "'")
                    else:
                        raise ValueError("Tipo não suportado: " + kind)
                execute = " EXECUTE sp345_plan" + ("(" + ",".join(values) + ")" if values else "")
                result = json.loads(sql("PREPARE sp345_plan AS " + query +
                    "; EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)" + execute + ";"))[0]
                emit({"stage": "plan", "variant": args.variant, "route": route, "query": query,
                      "parameter_types": types, "parameters": values, "result": result})
            except (RuntimeError, ValueError) as error:
                emit({"stage": "plan_error", "variant": args.variant, "route": route,
                      "query": query, "error": str(error)})
