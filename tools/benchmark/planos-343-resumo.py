#!/usr/bin/env python3
"""Resume as medições JSONL do benchmark 3.4.3 sem acessar serviços."""
import argparse
import json
import statistics

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("jsonl")
args = parser.parse_args()
with open(args.jsonl, encoding="utf-8") as source:
    records = [json.loads(line) for line in source if line.strip()]

print("# Comparação quantitativa 3.4.3\n")
print("Cada par é baseline → candidata. Valores são medianas das quatro rodadas; ")
print("SQL é o tempo acumulado dos comandos PostgreSQL em 10 requisições, em ms. ")
print("CPU é o tempo do processo da API em 10 requisições, em segundos; RSS é o valor final em MiB. ")
print("Faixa p95 é mínimo–máximo entre rodadas, em ms.\n")
print("| Duração | Rota | p50 ms | p95 ms | Faixa p95 | SQL ms | CPU s | RSS MiB | HTTP bytes |")
print("|---|---|---:|---:|---|---:|---:|---:|---:|")
for scenario in ("annual", "two_years", "three_years"):
    for route in ("active", "history", "detail", "days", "delays", "simulation", "position", "dashboard"):
        groups = [[r for r in records if r["stage"] == "measure" and r["scenario"] == scenario
                   and r["route"] == route and r["version"] == version] for version in ("before", "after")]
        if not all(groups):
            raise ValueError(f"Medição ausente: {scenario}/{route}")
        def median(group, key):
            return statistics.median(r[key] for r in group)
        def sql_ms(group):
            return statistics.median(next(p["ms"] for p in r["pg"] if p["kind"] == "command") for r in group)
        def pair(fn, precision):
            return " → ".join(f"{fn(g):.{precision}f}" for g in groups)
        ranges = " → ".join(f'{min(r["p95_ms"] for r in g):.1f}–{max(r["p95_ms"] for r in g):.1f}' for g in groups)
        label = {"annual": "1 ano", "two_years": "2 anos", "three_years": "3 anos"}[scenario]
        print(f'| {label} | {route} | {pair(lambda g: median(g, "p50_ms"), 2)} | '
              f'{pair(lambda g: median(g, "p95_ms"), 2)} | {ranges} | {pair(sql_ms, 1)} | '
              f'{pair(lambda g: median(g, "cpu_seconds"), 2)} | '
              f'{pair(lambda g: median(g, "rss_after") / 1048576, 0)} | '
              f'{pair(lambda g: median(g, "http_bytes_mean"), 0)} |')
