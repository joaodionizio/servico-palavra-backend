#!/usr/bin/env python3
"""Resume as medianas das quatro rodadas da comparação local."""
import csv
import json
from collections import defaultdict
from pathlib import Path
from statistics import median

root=Path(__file__).resolve().parents[2]
out=root/"docs/evidencias/entrega-3.4.6"
rows=[json.loads(line) for line in (out/"comparacao.jsonl").read_text().splitlines()]
groups=defaultdict(dict)
for row in rows:
    if row["stage"]=="measure":
        groups[(row["route"],row["width"])].setdefault(row["version"],[]).append(row)
def med(rows,key):
    return median(x[key] for x in rows)
with (out/"resumo-medicoes.csv").open("w",newline="") as f:
    writer=csv.writer(f, lineterminator="\n")
    writer.writerow(["rota","concorrencia","versao","rodadas","p50_ms","p95_ms","rps","p95_min_ms","p95_max_ms",
        "cpu_api_ms_req","cpu_pg_us_req","sql_comandos_req","sql_ms_req","aberturas_req","alocacao_bytes_req",
        "rss_api_max_bytes","mem_pg_max_bytes","resposta_bytes_req","pg_rx_bytes_req","pg_tx_bytes_req"])
    for (route,width),versions in sorted(groups.items()):
        for name,rs in sorted(versions.items()):
            delta=lambda section,key: median(x[section][key]/x["n"] for x in rs)
            writer.writerow([route,width,name,len(rs),*[round(med(rs,k),3) for k in ("p50_ms","p95_ms","rps")],
                round(min(x["p95_ms"] for x in rs),3),round(max(x["p95_ms"] for x in rs),3),
                *[round(delta("runtime_delta",k),3) for k in ("cpu_ms",) ],
                round(delta("pg_delta","cpu_us"),3),round(delta("runtime_delta","commands"),3),
                round(delta("runtime_delta","sql_ms"),3),round(delta("runtime_delta","opens"),3),
                round(delta("runtime_delta","allocated"),3),max(x["runtime_rss"] for x in rs),
                max(x["pg_memory"] for x in rs),round(med(rs,"response_bytes")/12,1),
                round(delta("pg_delta","rx"),1),round(delta("pg_delta","tx"),1)])
lines=["| Operação | p50 ms | p95 ms | req/s | Rodadas com p95 menor |",
       "|---|---:|---:|---:|---:|"]
for route in ("login","me","dashboard","active","history","days","delays","simulation","position","contents","filter","deep_page"):
    a,b=(groups[(route,12)][v] for v in ("baseline","final"))
    wins=sum(x["p95_ms"]>y["p95_ms"] for x,y in zip(a,b))
    fmt=lambda k:f'{med(a,k):.1f} → {med(b,k):.1f}'
    lines.append(f"| {route} | {fmt('p50_ms')} | {fmt('p95_ms')} | {fmt('rps')} | {wins}/4 |")
(out/"tabela-concorrencia-12.md").write_text("\n".join(lines)+"\n")
