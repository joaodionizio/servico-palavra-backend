#!/usr/bin/env python3
"""Compara páginas de produção em Chromium local em ordem intercalada."""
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

parser = argparse.ArgumentParser(description=__doc__)
for name in ("initial-api", "final-api", "initial-web", "final-web", "output"):
    parser.add_argument("--" + name, required=True)
args = parser.parse_args()
spec = importlib.util.spec_from_file_location("lab", Path(__file__).with_name("entrega-37-lab.py"))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
lab = module.Lab(args.final_api)
front = Path(args.final_web).resolve()


def port():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


rows = []
try:
    lab.setup()
    lab.create_api()
    lab.start_api()
    lab.seed_plan()
    lab.sql((module.ROOT / "tools/benchmark/conteudos-344-seed.sql").read_text()
            .replace('TRUNCATE "Conteudos" CASCADE;', '').replace("sp344-admin@example.invalid", "sp37-admin@example.invalid")
            .replace(":size", "24"))
    lab.sql("""INSERT INTO "Favoritos" ("Id","UsuarioId","ConteudoId","CriadoEm")
      SELECT md5('sp38-fav-'||i)::uuid,u."Id",md5('sp344-content-'||i)::uuid,now()
      FROM "Usuarios" u CROSS JOIN generate_series(1,6) i WHERE u."Email"='sp37-admin@example.invalid';
      INSERT INTO "PlanosBiblicosUsuario"
      SELECT (jsonb_populate_record(NULL::"PlanosBiblicosUsuario",to_jsonb(p) || jsonb_build_object(
      'Id',md5('sp38-history')::uuid::text,'Ativo',false,'Status',5,'Nome','Plano histórico sintético',
      'DuracaoDias',30,'DuracaoAnos',0,'DuracaoMeses',1,'DataInicio',(CURRENT_DATE-70)::text,
      'DataFimPrevista',(CURRENT_DATE-41)::text))).*
      FROM "PlanosBiblicosUsuario" p JOIN "Usuarios" u ON u."Id"=p."UsuarioId"
      WHERE u."Email"='sp37-admin@example.invalid' AND p."Ativo"=true;
      INSERT INTO "PlanosBiblicosDias" ("Id","PlanoBiblicoUsuarioId","DiaNumero","MesNumero","DataPrevista","LeiturasTexto","CriadoEm")
      SELECT md5('sp38-history-day-'||d)::uuid,md5('sp38-history')::uuid,d,1,CURRENT_DATE-71+d,
      'Leitura histórica '||d,now() FROM generate_series(1,30) d;""")
    lab.remove_api()
    with tempfile.TemporaryDirectory(prefix="sp38-nav-", dir="/private/tmp") as temp:
        home = Path(temp)
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", str(home/"tls-key.pem"),
            "-out", str(home/"tls-cert.pem"), "-days", "1", "-subj", "/CN=localhost",
            "-addext", "subjectAltName=IP:127.0.0.1,DNS:localhost"], check=True, capture_output=True)
        (home/"tls-key.pem").chmod(0o600)
        for round_no, order in enumerate((("initial", "final"), ("final", "initial")), 1):
            for version in order:
                lab.publish = str(Path(args.initial_api if version == "initial" else args.final_api).resolve())
                api_port, web, gateway = port(), port(), port()
                lab.create_api(host_port=api_port)
                lab.start_api()
                env = os.environ | {"SP35_HOME": temp, "SP35_FRONT": str(Path(args.initial_web if version == "initial" else args.final_web).resolve()),
                    "SP35_PORT": str(web), "SP35_GATEWAY": str(gateway), "SP35_API": str(api_port), "SP35_KEY": lab.key,
                    "NEXT_EXTRA_CA_CERTS": str(home/"tls-cert.pem"), "NODE_EXTRA_CA_CERTS": str(home/"tls-cert.pem"),
                    "NEXT_TELEMETRY_DISABLED": "1", "NEXT_PUBLIC_API_URL": "/api/backend",
                    "API_BACKEND_URL": f"http://127.0.0.1:{gateway}", "TRUSTED_CLIENT_IDENTITY_SOURCE": "disabled"}
                config = home/"private.json"
                output = home/"rows.json"
                fd = os.open(config, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
                with os.fdopen(fd, "w") as f:
                    json.dump({"url": f"https://127.0.0.1:{web}", "password": lab.admin_password, "output": str(output)}, f)
                with (home/"next.log").open("w") as log:
                    server = subprocess.Popen(["node", str(front/"scripts/performance/entrega-35-https.cjs")], cwd=front, env=env, stdout=log, stderr=log)
                    try:
                        deadline = time.monotonic()+90
                        while time.monotonic()<deadline:
                            try:
                                with urllib.request.urlopen(f"https://127.0.0.1:{web}/login", timeout=2,
                                        context=ssl._create_unverified_context()) as response:
                                    if response.status == 200: break
                            except OSError:
                                time.sleep(.1)
                        else:
                            raise RuntimeError("Next local indisponível.")
                        result = subprocess.run(["node", str(front/"scripts/performance/entrega-38-navegacao.cjs")],
                            cwd=front, env=env | {"SP38_BROWSER_CONFIG": str(config)}, capture_output=True, text=True)
                        if result.returncode:
                            raise RuntimeError("Navegação local falhou. " + result.stderr[:400])
                        rows.extend({"round": round_no, "version": version, **row} for row in json.loads(output.read_text()))
                    finally:
                        server.terminate()
                        server.wait(timeout=15)
                lab.remove_api()
    Path(args.output).write_text(json.dumps(rows, indent=2) + "\n")
finally:
    lab.clean()
