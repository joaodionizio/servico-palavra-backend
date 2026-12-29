#!/usr/bin/env python3
"""Compara o snapshot das migrations aos índices do laboratório."""
import json
from pathlib import Path
import re
import subprocess

root = Path(__file__).resolve().parents[2]
private = json.loads(Path("/private/tmp/sp345-private.json").read_text())
pg = private["lab"] + "-pg"
def run(*args):
    return subprocess.check_output(args, text=True).strip()
assert run("docker", "inspect", "--format", '{{ index .Config.Labels "servico-palavra.task" }}', pg) == "entrega-3.4.5"
def sql(query):
    return run("docker", "exec", pg, "psql", "-X", "-qAt", "-U", "sp345lab", "-d", "sp345lab", "-c", query)

snapshot = (root / "src/ServicoPalavra.Infrastructure/Persistence/Migrations/AppDbContextModelSnapshot.cs").read_text()
expected = []
for block in re.findall(r'modelBuilder.Entity\("[^"]+", b =>\s*\{(.*?)\n\s*\}\);', snapshot, re.S):
    table = re.search(r'b.ToTable\("([^"]+)"', block)
    if not table:
        continue
    for columns, tail in re.findall(r'b.HasIndex\(([^)]*)\)(.*?);', block, re.S):
        custom = re.search(r'HasDatabaseName\("([^"]+)"', tail)
        cols = re.findall(r'"([^"]+)"', columns)
        expected.append({"table": table[1], "name": custom[1] if custom else "IX_" + table[1] + "_" + "_".join(cols),
                         "columns": cols, "unique": ".IsUnique()" in tail})
actual = json.loads(sql("""SELECT coalesce(json_agg(x ORDER BY tablename,indexname),'[]') FROM
    (SELECT tablename,indexname,indexdef,pg_relation_size(quote_ident(schemaname)||'.'||quote_ident(indexname)) bytes
     FROM pg_indexes WHERE schemaname='public') x"""))
expected_names = {(x["table"], x["name"]) for x in expected}
actual_names = {(x["tablename"], x["indexname"]) for x in actual if not x["indexname"].startswith("PK_")}
migrations = json.loads(sql("""SELECT coalesce(json_agg("MigrationId" ORDER BY "MigrationId"),'[]')
    FROM "__EFMigrationsHistory" """))
print(json.dumps({"snapshot": expected, "actual": actual, "migrations": migrations,
    "missing": sorted(expected_names - actual_names), "extra": sorted(actual_names - expected_names)},
    ensure_ascii=False, indent=2))
