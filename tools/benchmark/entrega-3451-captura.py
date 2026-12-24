#!/usr/bin/env python3
"""Captura a forma SQL do dashboard anterior no laboratório."""
import json
from pathlib import Path
import runpy
h=runpy.run_path(str(Path(__file__).with_name("entrega-3451-bench.py")))
sql, Client, emit = (h[k] for k in ("sql","Client","emit"))
c=Client(0)
c.login()
sql("SELECT pg_stat_statements_reset()")
c.ok("separate","/api/dashboard/me")
statements=json.loads(sql("""SELECT coalesce(json_agg(x),'[]') FROM (
 SELECT query FROM pg_stat_statements
 WHERE dbid=(SELECT oid FROM pg_database WHERE datname=current_database())
 AND query LIKE 'SELECT%' AND query NOT ILIKE '%pg_stat_statements%'
 ORDER BY total_exec_time DESC) x"""))
emit({"stage":"diagnostic","variant":"separate","route":"dashboard","statements":statements})
