#!/usr/bin/env python3
"""Carrega a massa sintética exclusivamente no PostgreSQL rotulado da 3.4.6."""
from pathlib import Path
import runpy

root = Path(__file__).resolve().parent
lab = runpy.run_path(str(root / "entrega-346-lab.py"))
sql = lab["sql"]
if sql('SELECT count(*) FROM "BaseBiblica"') != "0" or sql('SELECT count(*) FROM "Conteudos"') != "0":
    raise SystemExit("A massa exige um laboratório ainda não carregado.")
me = sql("""SELECT "Id" FROM "Usuarios" WHERE "Email"='sp346-admin@example.invalid'""")
ids = [sql(f"SELECT md5('sp346-bench-user-{i}')::uuid") for i in (2, 3, 4)]
sql("""INSERT INTO "Usuarios" SELECT (jsonb_populate_record(NULL::"Usuarios",to_jsonb(u) ||
 jsonb_build_object('Id',v.id::text,'Email',v.email,'NormalizedEmail',upper(v.email),
 'UserName',v.email,'NormalizedUserName',upper(v.email),'SecurityStamp',v.id::text,
 'ConcurrencyStamp',v.id::text))).* FROM "Usuarios" u
 CROSS JOIN (VALUES ('%s'::uuid,'sp346-bench-2@example.invalid'),
 ('%s'::uuid,'sp346-bench-3@example.invalid'),('%s'::uuid,'sp346-bench-4@example.invalid')) v(id,email) WHERE u."Id"='%s'""" % (*ids, me))
# As variáveis do psql são definidas no mesmo processo da carga.
seed = (root / "planos-343-seed.sql").read_text().replace("generate_series(1, 40)", "generate_series(1, 12)")
sql("\n".join(f"\\set {k} {v}" for k,v in zip(("me","me2","me3"),ids)) + "\n" + seed)
contents = (root / "conteudos-344-seed.sql").read_text().replace('TRUNCATE "Conteudos" CASCADE;','').replace("sp344-admin@example.invalid","sp346-admin@example.invalid").replace(":size","30000")
sql(contents)
print("Massa sintética carregada", sql('SELECT (SELECT count(*) FROM "Conteudos"),(SELECT count(*) FROM "PlanosBiblicosDias"),(SELECT count(*) FROM "ProgressosLeitura")'))
