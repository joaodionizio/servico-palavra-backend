#!/usr/bin/env python3
"""Remove somente os dois contêineres e a rede rotulados do laboratório."""
import json
from pathlib import Path
import subprocess

private = Path("/private/tmp/sp345-private.json")
lab = json.loads(private.read_text())["lab"]
if lab != "sp345-lab-20261224":
    raise RuntimeError("Nome de laboratório inesperado.")
def run(*args):
    return subprocess.check_output(args, text=True).strip()
for name in (lab + "-api", lab + "-pg"):
    label = run("docker", "inspect", "--format", '{{ index .Config.Labels "servico-palavra.task" }}', name)
    if label != "entrega-3.4.5":
        raise RuntimeError("Contêiner sem o rótulo esperado.")
label = run("docker", "network", "inspect", "--format", '{{ index .Labels "servico-palavra.task" }}', lab)
if label != "entrega-3.4.5":
    raise RuntimeError("Rede sem o rótulo esperado.")
members = json.loads(run("docker", "network", "inspect", "--format", "{{json .Containers}}", lab))
if {v["Name"] for v in members.values()} != {lab + "-api", lab + "-pg"}:
    raise RuntimeError("A rede contém recursos inesperados.")
for name in (lab + "-api", lab + "-pg"):
    run("docker", "rm", "-f", name)
run("docker", "network", "rm", lab)
private.unlink()
print("Laboratório removido.")
