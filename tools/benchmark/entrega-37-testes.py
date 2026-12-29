#!/usr/bin/env python3
"""Executa a suíte em PostgreSQL local com schema já preparado, sem aplicar migrations."""
import importlib.util
import os
from pathlib import Path
import subprocess

spec = importlib.util.spec_from_file_location("lab", Path(__file__).with_name("entrega-37-lab.py"))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)

if __name__ == "__main__":
    lab = module.Lab(module.ROOT)
    try:
        lab.setup()
        # O nome e a credencial são os exigidos pela fixture de testes existente.
        lab.sql("CREATE ROLE servico_palavra_tests LOGIN SUPERUSER PASSWORD 'disposable-content-tests'")
        lab.docker("exec", lab.pg, "psql", "-X", "-v", "ON_ERROR_STOP=1", "-U", "sp37lab", "-d", "postgres",
                   "-c", "ALTER DATABASE sp37lab RENAME TO servico_palavra_content_tests")
        binding = lab.docker("port", lab.pg, "5432/tcp")
        port = binding.rsplit(":", 1)[1]
        if not binding.startswith("127.0.0.1:") or not port.isdigit():
            raise RuntimeError("Porta local inválida.")
        env = os.environ | {"SERVICO_PALAVRA_TEST_POSTGRES_PORT": port,
                            "SERVICO_PALAVRA_TEST_REQUIRE_POSTGRES": "true"}
        result = subprocess.run(["dotnet", "test", "ServicoPalavra.sln", "-c", "Release", "--no-restore"],
                                cwd=module.ROOT, env=env)
        raise SystemExit(result.returncode)
    finally:
        lab.clean()
