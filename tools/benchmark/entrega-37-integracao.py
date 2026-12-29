#!/usr/bin/env python3
"""Inicia Next, Chromium e API local, com indisponibilidade inicial controlada."""
import argparse
import importlib.util
import json
import os
from pathlib import Path
import socket
import ssl
import subprocess
import tempfile
import time
import urllib.request

spec = importlib.util.spec_from_file_location("lab", Path(__file__).with_name("entrega-37-lab.py"))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
FRONT = module.ROOT.parent / "servico-palavra-frontend/servico-palavra/apps/web"


def free_port():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


def wait_file(path, process, seconds=150):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        if path.exists():
            return
        if process.poll() is not None:
            raise RuntimeError("O processo de integração terminou antes da etapa esperada.")
        time.sleep(.1)
    raise RuntimeError("Tempo de integração excedido.")


def run(lab, output):
    lab.setup()
    lab.create_api()
    lab.start_api()
    lab.seed_plan()
    lab.remove_api()
    api_port = free_port()
    lab.create_api(host_port=api_port)
    lab.port = api_port
    with tempfile.TemporaryDirectory(prefix="sp37-browser-", dir="/private/tmp") as temp:
        home = Path(temp)
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", str(home / "tls-key.pem"),
            "-out", str(home / "tls-cert.pem"), "-days", "1", "-subj", "/CN=localhost",
            "-addext", "subjectAltName=IP:127.0.0.1,DNS:localhost"], check=True, capture_output=True)
        (home / "tls-key.pem").chmod(0o600)
        web, gateway = free_port(), free_port()
        env = os.environ | {"SP35_HOME": temp, "SP35_FRONT": str(FRONT), "SP35_PORT": str(web),
            "SP35_GATEWAY": str(gateway), "SP35_API": str(api_port), "SP35_KEY": lab.key,
            "NODE_EXTRA_CA_CERTS": str(home / "tls-cert.pem"), "NEXT_TELEMETRY_DISABLED": "1",
            "NEXT_PUBLIC_API_URL": "/api/backend", "API_BACKEND_URL": f"http://127.0.0.1:{gateway}",
            "TRUSTED_CLIENT_IDENTITY_SOURCE": "disabled"}
        processes = []
        try:
            with (home / "next.log").open("w") as log:
                next_times = []
                for _ in range(3):
                    started = time.perf_counter()
                    server = subprocess.Popen(["node", str(FRONT / "scripts/performance/entrega-35-https.cjs")],
                        cwd=FRONT, env=env, stdout=log, stderr=log)
                    processes.append(server)
                    deadline = time.monotonic() + 90
                    while time.monotonic() < deadline:
                        try:
                            with urllib.request.urlopen(f"https://127.0.0.1:{web}/login", timeout=2,
                                    context=ssl._create_unverified_context()) as response:
                                if response.status == 200:
                                    break
                        except OSError:
                            time.sleep(.1)
                    else:
                        raise RuntimeError("Next local indisponível.")
                    next_times.append((time.perf_counter() - started) * 1000)
                    if len(next_times) < 3:
                        server.terminate()
                        server.wait(timeout=15)
                config = home / "private.json"
                fd = os.open(config, os.O_WRONLY | os.O_CREAT, 0o600)
                with os.fdopen(fd, "w") as file:
                    json.dump({"url": f"https://127.0.0.1:{web}", "password": lab.admin_password,
                               "directory": temp, "output": str(home / "result.json")}, file)
                browser_log = (home / "browser.log").open("w")
                browser = subprocess.Popen(["node", str(FRONT / "scripts/performance/entrega-37-browser.cjs")],
                    cwd=FRONT, env=env | {"SP37_BROWSER_CONFIG": str(config)}, stdout=browser_log, stderr=browser_log)
                processes.append(browser)
                try:
                    wait_file(home / "login-started", browser)
                    time.sleep(3)
                    lab.start_api()
                    (home / "api-ready").write_text("ready")
                    wait_file(home / "revoke", browser)
                except RuntimeError as error:
                    details = (home / "browser.log").read_text().replace(lab.admin_password, "[redacted]").replace(lab.key, "[redacted]")
                    raise RuntimeError(str(error) + " " + details[:1500]) from error
                finally:
                    browser_log.close()
                lab.sql('''UPDATE "Usuarios" SET "SecurityStamp"=gen_random_uuid()::text WHERE "Email"='sp37-admin@example.invalid' ''')
                (home / "revoked").write_text("ready")
                if browser.wait(timeout=90) != 0:
                    raise RuntimeError("Integração Chromium falhou. Consulte a lógica do ensaio local.")
                result = json.loads((home / "result.json").read_text())
                result["next_local_ready_ms"] = module.summary(next_times)
                result["next_local_samples_ms"] = next_times
                Path(output).write_text(json.dumps(result, indent=2) + "\n")
        finally:
            for process in reversed(processes):
                if process.poll() is None:
                    process.terminate()
                    process.wait(timeout=15)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--publish", required=True)
    parser.add_argument("--output", required=True)
    args = parser.parse_args()
    lab = module.Lab(args.publish)
    try:
        run(lab, args.output)
    finally:
        lab.clean()
