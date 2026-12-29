#!/usr/bin/env python3
"""Consolida as duas repetições intercaladas da Entrega 3.4.5."""
import json
from pathlib import Path
import statistics

root = Path(__file__).resolve().parents[2] / "docs/evidencias/entrega-3.4.5"
groups = {}
for variant in ("baseline", "indices"):
    for repeat in (1, 2):
        for line in (root / f"bench-{variant}-{repeat}.jsonl").read_text().splitlines():
            row = json.loads(line)
            groups.setdefault((row["route"], row["profile"]), {}).setdefault(variant, []).append(row)

def pair(fn, digits=1):
    return " → ".join(f"{fn(groups[key][v]):.{digits}f}" for v in ("baseline", "indices"))
def med(path):
    def value(row):
        for part in path.split("."):
            row = row[part]
        return row
    return lambda rows: statistics.median(value(row) for row in rows)
def total_errors(rows):
    return sum(n for row in rows for status, n in row["statuses"].items() if status != "200")

print("# Benchmark da Entrega 3.4.5\n")
print("Pares: baseline → conjunto de índices experimentais. Mediana de duas rodadas; máximo de todas as amostras. "
      "Perfis 1, 4 e 12 indicam trabalhadores; paced usa intervalo de 175 ms. Cada rodada tem 12 requisições, "
      "ou 8 em paced. A API recebe 0,1 CPU e 512 MiB. Os mesmos usuários sintéticos são usados nas duas versões.\n")
print("| Rota | Perfil | p50 ms | p95 ms | Máx. ms | req/s | Erros |")
print("|---|---|---:|---:|---:|---:|---:|")
for key in groups:
    print(f"| {key[0]} | {key[1]} | {pair(med('p50_ms'))} | {pair(med('p95_ms'))} | "
          f"{pair(lambda rows: max(r['max_ms'] for r in rows))} | {pair(med('rps'))} | {pair(total_errors, 0)} |")
print("\n## Recursos por grupo de carga\n")
print("CPU do cgroup em ms; memória após a carga em MiB; alocações em MiB; SQL e abertura são somas EF em ms. "
      "Comandos e aberturas são totais do grupo. Bytes RX/TX incluem HTTP, PostgreSQL e a coleta de métricas. "
      "PIDs são a união das duas fotografias de sessões PostgreSQL, não uma contagem exata de novas conexões.\n")
print("| Rota | Perfil | CPU ms | Mem MiB | Aloc. MiB | GC 0/1/2 | EF | Aberturas | SQL ms | Abertura ms | RX/TX KiB | PIDs |")
print("|---|---|---:|---:|---:|---|---:|---:|---:|---:|---|---:|")
for key in groups:
    cpu = lambda rows: med("cgroup_delta.cpu_us")(rows) / 1000
    mem = lambda rows: med("memory_after")(rows) / 1048576
    alloc = lambda rows: med("runtime_delta.allocated")(rows) / 1048576
    wire = lambda rows: f"{med('cgroup_delta.rx')(rows)/1024:.0f}/{med('cgroup_delta.tx')(rows)/1024:.0f}"
    gc = lambda rows: "/".join(f"{med('runtime_delta.gen'+str(i))(rows):.0f}" for i in range(3))
    print(f"| {key[0]} | {key[1]} | {pair(cpu)} | {pair(mem)} | {pair(alloc)} | "
          f"{gc(groups[key]['baseline'])} → {gc(groups[key]['indices'])} | {pair(med('runtime_delta.commands'),0)} | "
          f"{pair(med('runtime_delta.opens'),0)} | {pair(med('runtime_delta.sql_ms'))} | "
          f"{pair(med('runtime_delta.open_ms'))} | {wire(groups[key]['baseline'])} → {wire(groups[key]['indices'])} | "
          f"{pair(med('physical_pids_observed'),0)} |")
