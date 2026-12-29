#!/usr/bin/env python3
"""Resume as rodadas do benchmark local de conteúdos."""
import argparse
import json
import statistics

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("jsonl")
args = parser.parse_args()
with open(args.jsonl, encoding="utf-8") as source:
    records = [json.loads(line) for line in source if line.strip()]

groups = {}
for record in records:
    if record["stage"] == "measure":
        key = (record["size"], record["route"], record["profile"])
        groups.setdefault(key, {}).setdefault(record["version"], []).append(record)

print("# Comparação de conteúdos da Entrega 3.4.4\n")
print("Pares mostram baseline e candidata. Latência, throughput, CPU e memória são medianas das rodadas.")
print("O máximo é o maior valor de todas as rodadas. SQL e tráfego são valores por requisição.")
print("CPU representa segundos do processo da API por grupo de carga.")
print("O tráfego PostgreSQL inclui o protocolo sem TLS observado no proxy local.\n")
print("| Base | Rota | Carga | p50 ms | p95 ms | Máximo ms | Desvio ms | req/s | CPU s | RSS MiB | SQL ms | PG recebido B | PG enviado B | HTTP B | Erros |")
print("|---:|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|")
for (size, route, profile), versions in groups.items():
    if set(versions) != {"before", "after"}:
        raise ValueError(f"Comparação incompleta para {size}/{route}/{profile}")
    def pair(fn, precision=2):
        return " → ".join(f"{fn(versions[v]):.{precision}f}" for v in ("before", "after"))
    def median(key):
        return lambda rows: statistics.median(r[key] for r in rows)
    def per_request(key):
        return lambda rows: statistics.median(r[key] / r["n"] for r in rows)
    def sql(rows):
        return statistics.median(next(p["ms"] for p in r["pg"] if p["kind"] == "command") / r["n"] for r in rows)
    def errors(rows):
        return sum(count for r in rows for status, count in r["statuses"].items() if status != "200")
    print(f"| {size} | {route} | {profile} | {pair(median('p50_ms'))} | {pair(median('p95_ms'))} | "
          f"{pair(lambda rows: max(r['max_ms'] for r in rows))} | {pair(median('stddev_ms'))} | "
          f"{pair(median('rps'))} | {pair(median('cpu_seconds'), 3)} | "
          f"{pair(lambda rows: median('rss_after')(rows) / 1048576, 0)} | {pair(sql)} | "
          f"{pair(per_request('pg_received_bytes'), 0)} | {pair(per_request('pg_sent_bytes'), 0)} | "
          f"{pair(per_request('http_bytes'), 0)} | {pair(errors, 0)} |")
