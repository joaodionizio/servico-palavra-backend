#!/usr/bin/env python3
"""Compara publicações locais com diagnóstico de startup desabilitado."""
import argparse
import importlib.util
import json
from pathlib import Path
import time

spec = importlib.util.spec_from_file_location("lab", Path(__file__).with_name("entrega-37-lab.py"))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class Lab(module.Lab):
    def create(self, name, *args):
        args = tuple("STARTUP_DIAGNOSTICS=false" if arg == "STARTUP_DIAGNOSTICS=true" else arg for arg in args)
        super().create(name, *args)


def run(baseline, candidate, rounds):
    lab = Lab(baseline)
    rows = []
    try:
        lab.setup()
        lab.create_api()
        lab.start_api()
        lab.seed_plan()
        lab.remove_api()
        for limited in (False, True):
            for iteration in range(rounds):
                order = ("baseline", "candidate") if iteration % 2 == 0 else ("candidate", "baseline")
                for version in order:
                    lab.publish = str(Path(baseline if version == "baseline" else candidate).resolve())
                    lab.create_api(limited=limited)
                    ready = lab.start_api()
                    started = time.perf_counter()
                    cookies = lab.login()
                    login = (time.perf_counter() - started) * 1000
                    started = time.perf_counter()
                    status, _, size = lab.request("GET", "/api/dashboard/me", cookies=cookies)
                    dashboard = (time.perf_counter() - started) * 1000
                    if status != 200:
                        raise RuntimeError("Dashboard local indisponível.")
                    started = time.perf_counter()
                    status, _, _ = lab.request("GET", "/api/dashboard/me", cookies=cookies)
                    warm = (time.perf_counter() - started) * 1000
                    if status != 200:
                        raise RuntimeError("Dashboard aquecido indisponível.")
                    rows.append({"limited": limited, "round": iteration + 1, "version": version,
                                 "ready_ms": ready, "login_ms": login, "dashboard_ms": dashboard,
                                 "warm_dashboard_ms": warm, "dashboard_bytes": size, "resources": lab.stats()})
                    lab.remove_api()
        return rows
    finally:
        lab.clean()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--baseline", required=True)
    parser.add_argument("--candidate", required=True)
    parser.add_argument("--output", required=True)
    parser.add_argument("--rounds", type=int, default=4)
    args = parser.parse_args()
    if not 2 <= args.rounds <= 8:
        raise SystemExit("Use de 2 a 8 rodadas.")
    Path(args.output).write_text(json.dumps(run(args.baseline, args.candidate, args.rounds), indent=2) + "\n")
