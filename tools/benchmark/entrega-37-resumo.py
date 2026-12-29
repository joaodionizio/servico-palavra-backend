#!/usr/bin/env python3
"""Gera tabelas a partir das amostras locais. p95 usa o posto mais próximo."""
import json
import math
from pathlib import Path
import statistics

ROOT = Path(__file__).resolve().parents[2] / "docs/evidencias/entrega-3.7"


def stats(values):
    ordered = sorted(values)
    return statistics.median(ordered), ordered[math.ceil(.95 * len(ordered)) - 1], ordered[-1]


def fmt(values):
    return " / ".join(f"{v:.1f}" for v in stats(values))


lines = ["# Evidências numéricas locais da Entrega 3.7", "",
         "Tempos em ms. Cada célula contém p50 / p95 / máximo. O p95 usa o posto mais próximo. "
         "Com três rodadas, p95 coincide com o máximo. Os cenários de leitura têm 12 amostras.", "",
         "## Inicialização e primeira utilização", "",
         "| Versão | Cenário | Métrica | p50 / p95 / máximo | n |",
         "|---|---|---|---:|---:|"]
data = {}
for version in ("baseline", "candidate", "seed-experiment"):
    rows = json.loads((ROOT / f"{version}.json").read_text())
    data[version] = rows
    for scenario in ("first_seed", "cold_api", "limited", "cold_api_delayed", "cold_both", "db_recovery"):
        subset = [r for r in rows if r["scenario"] == scenario]
        for key in ("ready_ms", "api_ready_ms", "postgres_restart_ms", "login_ms", "dashboard_ms",
                    "warm_dashboard_ms", "unavailable_ms", "recovered_request_ms"):
            values = [r[key] for r in subset if key in r]
            if values:
                lines.append(f"| {version} | {scenario} | {key} | {fmt(values)} | {len(values)} |")
        if scenario in ("cold_api", "limited"):
            for label, keys in (("login + dashboard", ("login_ms", "dashboard_ms")),
                                ("health + login + dashboard", ("ready_ms", "login_ms", "dashboard_ms"))):
                values = [sum(r[key] for key in keys) for r in subset]
                lines.append(f"| {version} | {scenario} | {label} | {fmt(values)} | {len(values)} |")
lines += ["", "## Fases de inicialização", "",
          "As fases de conexão são subconjunto da operação de schema/seed e os tempos acumulados se sobrepõem. "
          "O runtime anterior a Main e o agendamento do contêiner não são medidos isoladamente.", "",
          "| Versão | Cenário | Fase | p50 / p95 / máximo | n |", "|---|---|---|---:|---:|"]
for version in ("baseline", "candidate", "seed-experiment"):
    for scenario in ("cold_api", "limited", "cold_api_delayed"):
        subset = [r for r in data[version] if r["scenario"] == scenario]
        for stage in ("configuration", "service_registration", "host_build", "context_and_model",
                      "database_connection", "database_schema", "seed", "data_protection_store",
                      "main_to_app_built_ms", "main_to_host_started"):
            values = [r["stages"][stage] for r in subset if stage in r.get("stages", {})]
            if values:
                lines.append(f"| {version} | {scenario} | {stage} | {fmt(values)} | {len(values)} |")
lines += ["", "## Leituras do Plano Bíblico", "",
          "| Versão | Atraso por sentido | Concorrência | Rota | p50 / p95 / máximo | SQL total em 12 leituras | Bytes HTTP por leitura |",
          "|---|---:|---:|---|---:|---:|---:|"]
for version in ("baseline", "candidate", "seed-experiment"):
    for row in data[version]:
        if row["scenario"] != "summary_comparison":
            continue
        latency = row["latency_ms"]
        times = " / ".join(f"{latency[k]:.1f}" for k in ("p50", "p95", "max"))
        lines.append(f"| {version} | {row['delay_ms_per_direction']} | {row['concurrency']} | {row['version']} | {times} | {row['sql_calls']} | {row['body_bytes']:.0f} |")
lines += ["", "## Recursos do contêiner da API", "",
          "| Versão | Cenário | CPU acumulada em s, p50 / p95 / máximo | Pico de memória em MiB, p50 / p95 / máximo |",
          "|---|---|---:|---:|"]
for version in ("baseline", "candidate", "seed-experiment"):
    for scenario in ("cold_api", "limited"):
        resources = [r["resources"] for r in data[version] if r["scenario"] == scenario]
        cpu = [r["cpu_usage_usec"] / 1e6 for r in resources]
        memory = [r["memory_peak_bytes"] / 2**20 for r in resources if r["memory_peak_bytes"] is not None]
        lines.append(f"| {version} | {scenario} | {fmt(cpu)} | {fmt(memory) if memory else 'indisponível'} |")
lines += ["", "Os arquivos JSON preservam as amostras. CPU acumulada e pico incluem a utilização da API até a coleta, "
          "incluindo login e duas leituras do dashboard. Os bytes são corpos HTTP sem compressão no ensaio. "
          "A contagem SQL é de pg_stat_statements e inclui autenticação e comandos auxiliares. "
          "O cenário legacy agrega as duas rotas anteriores. O proxy adiciona 15 ms por bloco TCP e sentido, "
          "uma aproximação de laboratório, sem reproduzir a rede de um provedor.", ""]
(ROOT / "resumo.md").write_text("\n".join(lines))
