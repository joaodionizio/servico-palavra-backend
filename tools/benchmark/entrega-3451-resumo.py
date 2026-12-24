#!/usr/bin/env python3
"""Resume as rodadas e planos preservados da 3.4.5.1."""
from collections import defaultdict
import json
from pathlib import Path
from statistics import median

directory=Path(__file__).resolve().parents[2]/"docs/evidencias/entrega-3.4.5.1"
def records(name):
    return list(map(json.loads,(directory/name).read_text().splitlines()))
def m(rows,key):
    return median(r[key] for r in rows)
def fmt(n):
    return f"{n:.1f}".replace(".",",")
print("# Resumo das medições da 3.4.5.1\n")
print("## Dashboard sustentado\n")
print("Medianas das quatro rodadas de 60 requisições, 12 simultâneas. Cada célula de latência representa a mediana dos percentis de cada rodada.\n")
print("| Grupo | Consulta | p50 ms | p95 ms | req/s | p95 por rodada ms | CPU API ms | CPU PG ms | Alocação MiB/req | Abertura lógica ms/req |")
print("|---|---|---:|---:|---:|---|---:|---:|---:|---:|")
groups=defaultdict(list)
for r in records("dashboard-sustained.jsonl"):
    if r["stage"]=="measure":
        groups[r["group"],r["variant"]].append(r)
for (group,variant),rows in sorted(groups.items()):
    cpu=median(r["api_delta"]["cpu_us"]/1000 for r in rows)
    pg=median(r["pg_delta"]["cpu_us"]/1000 for r in rows)
    alloc=median(r["runtime_delta"]["allocated"]/r["n"]/1048576 for r in rows)
    opening=median(r["runtime_delta"]["open_ms"]/r["n"] for r in rows)
    rounds=" / ".join(str(round(r["p95_ms"])) for r in sorted(rows,key=lambda r:r["repeat"]))
    print(f"| {group} | {variant} | {fmt(m(rows,'p50_ms'))} | {fmt(m(rows,'p95_ms'))} | {fmt(m(rows,'rps'))} | {rounds} | {fmt(cpu)} | {fmt(pg)} | {fmt(alloc)} | {fmt(opening)} |")
print("\n## Rotas públicas\n")
print("Medianas de quatro rodadas com 12 requisições e concorrência 4. A busca ampla usa página profunda.\n")
print("| Grupo | Rota | p50 ms | p95 ms | req/s |")
print("|---|---|---:|---:|---:|")
groups=defaultdict(list)
for r in records("benchmark.jsonl"):
    if r["stage"]=="measure" and r["route"]!="dashboard":
        groups[r["group"],r["route"]].append(r)
for (group,route),rows in sorted(groups.items()):
    print(f"| {group} | {route} | {fmt(m(rows,'p50_ms'))} | {fmt(m(rows,'p95_ms'))} | {fmt(m(rows,'rps'))} |")
print("\n## Escrita e WAL\n")
print("Atualização de 100 títulos em transação revertida. A primeira repetição pode incluir imagens completas de páginas no WAL.\n")
print("| Grupo | Mediana ms | WAL mediano bytes |")
print("|---|---:|---:|")
for group in ("baseline","contents","dashboard","trgm","both","trgm_titulo","trgm_resumo","trgm_descricao"):
    rows=records("writes-"+group+".jsonl")
    print(f"| {group} | {fmt(m(rows,'execution_ms'))} | {round(median(r['plan']['WAL Bytes'] for r in rows))} |")
print("\n## Tamanho dos índices\n")
print("| Índice | Bytes |")
print("|---|---:|")
for name in ("contents","dashboard","trgm"):
    for r in records("index-"+name+".jsonl"):
        print(f"| {r['name']} | {r['bytes']} |")
print("\n## Planos\n")
print("Medianas de duas execuções EXPLAIN ANALYZE com buffers. Os parâmetros foram reconstruídos a partir das consultas normalizadas.\n")
print("| Grupo | Listagem ms | Busca rara página ms | Busca rara contagem ms | Recentes ms | Janela ms |")
print("|---|---:|---:|---:|---:|---:|")
for group in ("baseline","contents","dashboard","trgm","both"):
    selected=defaultdict(list)
    for repeat in (1,2):
        for r in records(f"plans-{group}-{repeat}.jsonl"):
            if r["stage"]!="plan": continue
            q=r["query"]
            if r["route"]=="contents" and 'SELECT c1.' in q: key="list"
            elif r["route"]=="rare" and 'SELECT c1.' in q: key="rare"
            elif r["route"]=="rare" and 'count(*)' in q: key="count"
            elif r["route"]=="dashboard" and 'ROW_NUMBER' in q: key="window"
            elif r["route"]=="dashboard" and 'ORDER BY COALESCE(c.' in q: key="recent"
            else: continue
            selected[key].append(r["result"]["Execution Time"])
    print("| "+group+" | "+" | ".join(fmt(median(selected[k])) if selected[k] else "—" for k in ("list","rare","count","recent","window"))+" |")
print("\n## Recursos do dashboard sustentado\n")
print("Medianas por rodada. RX e TX incluem HTTP, PostgreSQL e observação. Memória em MiB, tráfego em KiB. Os contadores de abertura lógica incluem abertura e espera pelo pool.\n")
print("| Grupo | Consulta | Memória API | Pico API | Memória PG | RX API | TX API | Comandos EF/req | PIDs observados | CPU limitada API ms |")
print("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|")
groups=defaultdict(list)
for r in records("dashboard-sustained.jsonl"):
    if r["stage"]=="measure":
        groups[r["group"],r["variant"]].append(r)
for (group,variant),rows in sorted(groups.items()):
    vals=[median(r["api_memory"]/1048576 for r in rows),
          median(r["api_peak"]/1048576 for r in rows),
          median(r["pg_memory"]/1048576 for r in rows),
          median(r["api_delta"]["rx"]/1024 for r in rows),
          median(r["api_delta"]["tx"]/1024 for r in rows),
          median(r["runtime_delta"]["commands"]/r["n"] for r in rows),
          median(r["physical_pids_observed"] for r in rows),
          median(r["api_delta"]["throttled_us"]/1000 for r in rows)]
    print(f"| {group} | {variant} | "+" | ".join(map(fmt,vals))+" |")
print("\n## Concorrência da carga curta\n")
print("Medianas das quatro rodadas de 12 requisições. O perfil é a largura máxima de cada lote.\n")
print("| Grupo | Consulta | Concorrência | p50 ms | p95 ms | req/s |")
print("|---|---|---:|---:|---:|---:|")
groups=defaultdict(list)
for r in records("benchmark.jsonl"):
    if r["stage"]=="measure" and r["route"]=="dashboard":
        groups[r["group"],r["variant"],r["width"]].append(r)
for (group,variant,width),rows in sorted(groups.items()):
    print(f"| {group} | {variant} | {width} | {fmt(m(rows,'p50_ms'))} | {fmt(m(rows,'p95_ms'))} | {fmt(m(rows,'rps'))} |")
